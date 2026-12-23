using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // By Claude (0.41.0). "Import image as layer": a PNG or JPG is placed on the
    // texture shown in 2D view before anything changes. While placing, the image
    // can be moved, scaled, rotated and tiled. The model and the 2D view show the
    // result live through a temporary GPU texture (current texture + image).
    // Place writes it once into a new normal layer (one Undo step); Cancel leaves
    // the document untouched.
    internal sealed class ImagePlacement
    {
        internal TexturePaintDocument Document;
        internal string Name;
        internal Texture2D Image, Gray;
        internal Color32[] Pixels;
        internal Vector2 Center;
        internal float ScaleX = 1, ScaleY = 1, Angle;
        internal bool Tile, CropToMeshUvs;
        // By Claude (0.50.67): mirrored left-right / top-bottom around Center, before size and angle.
        internal bool FlipX, FlipY;
        // By Claude (0.43.15): Reset returns here; set for "Transform layer" (see TexturePaintLayerTransform.cs).
        internal Vector2 Home;
        internal TexturePaintLayer TransformLayer;
        internal Dictionary<int, byte[]> TransformTiles;
        internal int SourceX, SourceY;
        internal int Width, Height;
        internal bool NormalImage;
        internal ImageProjector Projector; // By Claude (0.50.167): set when the image is projected onto the model
        internal Vector2 HalfSize { get { return new Vector2(Width * ScaleX * .5f, Height * ScaleY * .5f); } }
        internal Vector2 ToTexture(Vector2 local)
        {
            float r = Angle * Mathf.Deg2Rad, c = Mathf.Cos(r), s = Mathf.Sin(r);
            return Center + new Vector2(local.x * c - local.y * s, local.x * s + local.y * c);
        }
        internal Vector2 ToLocal(Vector2 texture)
        {
            float r = Angle * Mathf.Deg2Rad, c = Mathf.Cos(r), s = Mathf.Sin(r);
            Vector2 d = texture - Center;
            return new Vector2(d.x * c + d.y * s, -d.x * s + d.y * c);
        }
        // By Claude (0.50.67): image pixel coordinates (u, v) for a texture pixel offset (dx, dy) from Center.
        internal Vector2 ImageCoordinate(float dx, float dy, float cos, float sin, float invX, float invY)
        {
            float x = dx * cos + dy * sin, y = -dx * sin + dy * cos;
            if (FlipX) x = -x;
            if (FlipY) y = -y;
            return new Vector2(x * invX + Width * .5f - .5f, y * invY + Height * .5f - .5f);
        }
        internal void DestinationBounds(int w, int h, out int x0, out int y0, out int x1, out int y1)
        {
            x0 = y0 = 0; x1 = w; y1 = h;
            if (!Tile)
            {
                float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
                Vector2 half = HalfSize;
                foreach (var corner in new[] { new Vector2(-half.x, -half.y), new Vector2(half.x, -half.y), new Vector2(half.x, half.y), new Vector2(-half.x, half.y) })
                {
                    Vector2 t = ToTexture(corner);
                    minX = Mathf.Min(minX, t.x); maxX = Mathf.Max(maxX, t.x); minY = Mathf.Min(minY, t.y); maxY = Mathf.Max(maxY, t.y);
                }
                x0 = Mathf.Clamp(Mathf.FloorToInt(minX) - 1, 0, w); x1 = Mathf.Clamp(Mathf.CeilToInt(maxX) + 1, 0, w);
                y0 = Mathf.Clamp(Mathf.FloorToInt(minY) - 1, 0, h); y1 = Mathf.Clamp(Mathf.CeilToInt(maxY) + 1, 0, h);
            }
        }

        // Bilinear sampling with independent coverage keeps hidden RGB out of soft edges.
        internal bool Sample(float u, float v, out float red, out float green, out float blue, out float alpha)
        {
            int iw = Width, ih = Height;
            int ux = Mathf.FloorToInt(u), vy = Mathf.FloorToInt(v);
            float fx = u - ux, fy = v - vy;
            float ar = 0, ag = 0, ab = 0, aa = 0;
            for (int k = 0; k < 4; k++)
            {
                int sx = ux + (k & 1), sy = vy + (k >> 1);
                float weight = ((k & 1) != 0 ? fx : 1 - fx) * ((k >> 1) != 0 ? fy : 1 - fy);
                if (weight <= 0) continue;
                if (Tile) { sx %= iw; if (sx < 0) sx += iw; sy %= ih; if (sy < 0) sy += ih; }
                else if (sx < 0 || sy < 0 || sx >= iw || sy >= ih) continue;
                Color32 c = Pixels[sy * iw + sx];
                float a = c.a * weight;
                ar += c.r * a; ag += c.g * a; ab += c.b * a; aa += a;
            }
            if (aa < .5f) { red = green = blue = alpha = 0; return false; }
            alpha = aa / 255f;
            red = ar / aa; green = ag / aa; blue = ab / aa;
            return true;
        }

        // The pixel array is immutable for the duration of a placement.
        internal ImagePlacement Snapshot() { return (ImagePlacement)MemberwiseClone(); }

        internal void Dispose()
        {
            if (Image) UnityEngine.Object.Destroy(Image);
            if (Gray) UnityEngine.Object.Destroy(Gray);
            Image = Gray = null; Pixels = null;
            if (Projector != null) { Projector.Dispose(); Projector = null; } // By Claude (0.50.167)
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private const int MaxImportSize = 8192, MaxTileCopies = 20000;
        private ImagePlacement placement;
        private RenderTexture placementRt;
        private Material placementBlend, placementMasked;
        private bool placementPreview = true, placementOverlayDirty, scrollToPlacement;
        private int placementDrag, placementControl;
        private Vector2 placementGrab, placementStartCenter, placementStartLocal;
        private float placementStartX, placementStartY, placementStartAngle, placementGrabAngle, nextPlacementMaskPreview;
        private string placementKey = "", placementStatus = "";
        private static string lastImageFolder;
        // Buttons and keys only request; Tick acts between GUI passes so the
        // window layout never changes in the middle of an event.
        private const int RequestPlace = 1, RequestCancel = 2, RequestImport = 3, RequestTransform = 4;
        private int placementRequest;
        private int normalImportRendererId, normalImportSlot;
        private bool AtNormalImportTarget
        {
            get { return IsNormalTarget && target && target.GetInstanceID() == normalImportRendererId && slot == normalImportSlot; }
        }

        private sealed class NumberBox { internal string Text = ""; internal float Shown = float.NaN; }
        private readonly NumberBox placeX = new NumberBox(), placeY = new NumberBox(), placeW = new NumberBox(), placeH = new NumberBox(), placeAngle = new NumberBox();
        // By Claude (0.50.67): 2D view only: how much the moving image is faded (0..1).
        private readonly NumberBox placeSeeThrough = new NumberBox();
        private float placementSeeThrough;

        private bool Placing { get { return placement != null && document != null && placement.Document == document; } }
        private bool PlacementOnModel { get { return Placing && placementPreview && placementRt && placementRt.IsCreated(); } }

        // Used by the preview binding: while placing, the model shows the image too.
        private Texture PlacementSource(Texture texture)
        {
            return PlacementOnModel ? placementRt : texture;
        }

        private bool CanImportImage
        {
            get { return normalBrushImport == null && document != null && enabled && CanEditTarget && CheckedMeshesAllowPlacement && !UvEditing && !makerFraming && !Busy && !gesture && !finishStroke && placement == null && !document.InStroke; }
        }

        private string ImportImageHint
        {
            get
            {
                string block = SharedPlacementBlock; if (block != null) return block; // By Claude (0.50.111, 0.50.126)
                if (UvEditing) return "Finish UV editing to import an image.";
                if (document != null && document.Layers.Count >= TexturePaintDocument.MaxLayers) return "This texture already has 16 layers. Delete or combine layers to import an image.";
                if (IsNormalTarget) return "Choose a normal-map or grayscale height PNG, check its detected format and green direction, then place it on a new layer." + PlacementScopeNote(false);
                return (CanProjectImage ? "Choose Flat on the shown texture, or Project to put the image on the model so each checked garment takes its part inside its own UVs. " : "") + // By Claude (0.50.167)
                    "Choose a PNG or JPG up to 8192 × 8192 pixels. Large images need enough free painting memory to open. Move, scale, rotate or tile the preview, then press Place to add it as a layer." + PlacementScopeNote(false);
            }
        }

        // ---- Starting and ending ----

        private void BeginImagePlacement()
        {
            if (!CanImportImage) return;
            if (document.Layers.Count >= TexturePaintDocument.MaxLayers) throw new InvalidOperationException("Each texture supports up to 16 painting layers.");
            string folder = !string.IsNullOrEmpty(lastImageFolder) && Directory.Exists(lastImageFolder) ? lastImageFolder : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            if (IsNormalTarget)
            {
                normalImportRendererId = target.GetInstanceID();
                normalImportSlot = slot;
                string normalPath = TexturePaintFileDialog.Choose(false, folder, "", "PNG images\0*.png\0\0", "png");
                if (!string.IsNullOrEmpty(normalPath)) { lastImageFolder = Path.GetDirectoryName(normalPath); BeginNormalImageImport(normalPath, document); }
                else projectionRequested = false; // By Claude (0.50.167)
                return;
            }
            string path = TexturePaintFileDialog.Choose(false, folder, "", "Images (PNG, JPG)\0*.png;*.jpg;*.jpeg\0\0", "png");
            if (string.IsNullOrEmpty(path)) { projectionRequested = false; return; } // By Claude (0.50.167)
            lastImageFolder = Path.GetDirectoryName(path);
            bool singleChannel = SingleChannelBits(ChannelBits);
            int width, height;
            byte[] encoded = ReadPlacementImage(path, singleChannel, out width, out height);
            var next = new ImagePlacement { Document = document, Width = width, Height = height };
            try
            {
                var image = next.Image = new Texture2D(2, 2, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave };
                if (!image.LoadImage(encoded, false)) throw new IOException("This file could not be read as a PNG or JPG image.");
                if (image.width != width || image.height != height) throw new IOException("The decoded image size differs from its PNG or JPG header.");
                image.wrapMode = TextureWrapMode.Clamp; image.filterMode = FilterMode.Bilinear;
                next.Pixels = image.GetPixels32();
                string name = Path.GetFileNameWithoutExtension(path).Trim();
                if (name.Length > 40) name = name.Substring(0, 40);
                next.Name = name.Length == 0 ? "Image" : name;
                next.Center = next.Home = new Vector2(document.Width * .5f, document.Height * .5f);
                // A one-channel target (masks, transparency only) receives the image's brightness.
                if (singleChannel) next.Gray = GrayCopy(next.Pixels, width, height);
            }
            catch { next.Dispose(); throw; }
            StartImagePlacement(next);
        }

        private void StartImagePlacement(ImagePlacement next)
        {
            placement = next; placementPreview = true; placementStatus = ""; placementDrag = 0; scrollToPlacement = true;
            placementKey = ""; placementOverlayDirty = true; showInspect = true;
            placementInSelection = false; placementMask = null; placementMaskKey = null; nextReferenceRefresh = 0;
            AttachRequestedProjector(next); // By Claude (0.50.167)
            RenderPlacement();
            if (previewEnabled) ApplyPreview();
            Message(next.Projector != null
                ? "Projecting " + next.Name + " (" + next.Width + " × " + next.Height + ") onto the model. Drag it on the model to move it, then press Place or Cancel."
                : "Placing " + next.Name + " (" + next.Width + " × " + next.Height + "). Adjust it in 2D view, then press Place or Cancel.");
        }

        private byte[] ReadPlacementImage(string path, bool singleChannel, out int width, out int height)
        {
            using (var reader = new BinaryReader(File.OpenRead(path)))
            {
                Stream file = reader.BaseStream;
                long length = file.Length;
                if (length > 256L * 1024 * 1024) throw new IOException("The image file is larger than 256 MB.");
                PlacementImageHeader.ReadDimensions(file, out width, out height);
                if (width > MaxImportSize || height > MaxImportSize) throw new IOException("Images up to 8192 × 8192 pixels can be imported.");

                // Budget a readable source texture and its Color32 copy. Masks also need
                // a grayscale pixel array and texture while building their preview.
                long sourceBytes = (long)width * height * (singleChannel ? 16 : 8);
                long previewBytes = (long)document.Width * document.Height * 4;
                EnsureWorkspaceGrowth(length + sourceBytes + previewBytes);

                byte[] encoded = reader.ReadBytes((int)length);
                if (encoded.Length != length) throw new EndOfStreamException("The image file ended before it could be read.");
                return encoded;
            }
        }

        private void EndImagePlacement()
        {
            if (placement == null) return;
            EndImageProjection(); // By Claude (0.50.167)
            var ended = placement; placement = null; placementDrag = 0;
            if (picker != null && picker.OpenId == PlacementGridColorId) picker.Close(); // By Claude (0.50.219)
            if (ended.TransformLayer != null && ended.Document != null) ended.Document.ShowAfterTransform(); // By Claude (0.43.15)
            if (placementControl != 0 && GUIUtility.hotControl == placementControl) GUIUtility.hotControl = 0;
            placementControl = 0;
            ResetNormalPlacement();
            ended.Dispose();
            foreach (var edit in overlayEdits.Values) if (edit.Document == ended.Document) edit.Revision = -1;
            if (document == ended.Document && previewEnabled) ApplyPreview();
            // Never leave the model pointing at the preview texture that is released next.
            if (previewMaterial && placementRt && document != null && previewMaterial.HasProperty(document.Property) &&
                previewMaterial.GetTexture(document.Property) == placementRt) RestorePreview();
            RestorePlacementReferences();
            nextReferenceRefresh = 0;
            ReleasePlacementTextures();
        }

        private void CancelImagePlacement(string reason)
        {
            if (placement == null) return;
            bool cancelledTransform = placement.TransformLayer != null;
            EndImagePlacement();
            Message(reason ?? (cancelledTransform ? "The layer was not changed." : "The image was not placed. The texture is unchanged."));
        }

        private void ReleasePlacementTextures()
        {
            ResetSkinImagePlacement();
            if (placementRt) { placementRt.Release(); UnityEngine.Object.Destroy(placementRt); }
            placementRt = null;
            if (placementMaskTexture) UnityEngine.Object.Destroy(placementMaskTexture);
            placementMaskTexture = null; placementMask = null; placementMaskKey = null;
            placementMaskUvs = null; placementMaskTriangles = null; placementGeometryKey = null;
        }

        private void DisposeImagePlacement()
        {
            CancelNormalBrushImport();
            ResetNormalPlacement();
            DisposeProjectionOverlay(); // By Claude (0.50.167)
            ReleasePlacementGrid3D(); // By Claude (0.50.219)
            if (placement != null) { placement.Dispose(); placement = null; }
            ReleasePlacementTextures();
            if (placementBlend) UnityEngine.Object.Destroy(placementBlend);
            if (placementMasked) UnityEngine.Object.Destroy(placementMasked);
            placementBlend = placementMasked = null;
            if (placementMaskWriter) UnityEngine.Object.Destroy(placementMaskWriter);
            if (placementStencil) UnityEngine.Object.Destroy(placementStencil);
            placementMaskWriter = placementStencil = null;
        }

        // From Tick: the placement belongs to one open texture and ends with it.
        private void TickImagePlacement()
        {
            int request = placementRequest; placementRequest = 0;
            if (placement == null && request == 0 && (normalBrushImport == null || normalBrushImport.LayerTarget == null)) return;
            bool canPlace = enabled && active && InProjectWork && !uniformHeld && CanEditTarget && !makerFraming && !UvEditing && CheckedMeshesAllowPlacement; // By Claude (0.50.111, 0.50.126)
            if (normalBrushImport != null && normalBrushImport.LayerTarget != null)
            {
                if (!canPlace || document != normalBrushImport.LayerTarget || !AtNormalImportTarget)
                    CancelNormalBrushImport();
                else if (normalBrushImport.Done) Attempt(FinishNormalBrushConversion);
            }
            if (placement != null && (!canPlace || placement.Document != document || (placement.NormalImage && !AtNormalImportTarget)))
            { CancelImagePlacement(TransformingLayer ? "The transform was cancelled because the texture or editing mode changed. The layer was not changed." : "The image was not placed because the texture or editing mode changed. The texture is unchanged."); return; }
            if (!canPlace) return;
            if (request == RequestImport) Attempt(BeginImagePlacement);
            else if (request == RequestTransform) Attempt(BeginLayerTransform);
            else if (request == RequestCancel) { CancelImagePlacement(null); return; }
            if (placement == null) return;
            if (!TransformStillValid())
            { CancelImagePlacement("The transform was cancelled because the layers changed. The layer was not changed."); return; }
            if (request == RequestPlace) { Attempt(PlaceImage); return; }
            if (TickProjectionCommit()) return; // By Claude (0.50.168)
            if (placement.Tile && TooManyTiles(placement, document.Width, document.Height))
            { placement.Tile = false; placementStatus = "Tiling was turned off because the image became too small to tile."; }
            RenderPlacement();
            if (mode == ClothingMaskMode && PlacementOnModel && Time.realtimeSinceStartup >= nextPlacementMaskPreview)
            { nextPlacementMaskPreview = Time.realtimeSinceStartup + .05f; if (previewEnabled) ApplyPreview(); }
        }

        // ---- Live preview (GPU) ----

        private Texture PlacementBase()
        {
            return GpuPreviewCurrent(gpuMain) ? (Texture)gpuMain.Preview : paintedTexture;
        }

        private void RenderPlacement()
        {
            if (!Placing) return;
            if (placement.Projector != null) { RenderProjectionPlacement(); return; } // By Claude (0.50.167)
            if (placement.NormalImage) { RenderNormalPlacement(); return; }
            if (ViewingOverlay && !TransformingLayer) { RenderSkinImagePlacement(); return; }
            Texture source = PlacementBase();
            if (!source) return;
            int w = document.Width, h = document.Height;
            if (!placementRt || placementRt.width != w || placementRt.height != h)
            {
                ReleasePlacementTextures();
                placementRt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default)
                { name = "Clothing Fit image placement", hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear };
                if (!placementRt.Create()) throw new InvalidOperationException("The image preview could not be created.");
            }
            else if (!placementRt.IsCreated() && !placementRt.Create()) throw new InvalidOperationException("The image preview could not be created.");
            int bits = ChannelBits;
            bool masked = UpdatePlacementMask();
            Material material = masked ? PlacementStencilMaterial(bits) : PlacementMaterial(bits);
            var p = placement;
            Texture2D image = p.Gray ? p.Gray : p.Image;
            image.wrapMode = p.Tile ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
            var previous = RenderTexture.active; bool srgb = GL.sRGBWrite;
            try
            {
                Graphics.Blit(source, placementRt);
                // By Claude (0.43.36): same rule as the paint preview (TexturePaintPreview).
                // With sRGB writing off in Linear color space, the image's decoded
                // colors were stored without re-encoding and shown darker and more
                // saturated until Place. Pixel values now pass through unchanged.
                RenderTexture.active = placementRt; GL.sRGBWrite = QualitySettings.activeColorSpace == ColorSpace.Linear;
                if (masked) WritePlacementStencil();
                material.mainTexture = image;
                GL.PushMatrix();
                try
                {
                    GL.LoadOrtho();
                    if (!material.SetPass(0)) throw new InvalidOperationException("The image preview could not be drawn.");
                    GL.Begin(GL.QUADS);
                    try
                    {
                        GL.Color(Color.white);
                        int x0 = 0, x1 = 0, y0 = 0, y1 = 0;
                        if (p.Tile) TileRange(p, w, h, out x0, out x1, out y0, out y1);
                        Vector2 size = p.HalfSize * 2;
                        float u0 = p.FlipX ? 1 : 0, u1 = 1 - u0, v0 = p.FlipY ? 1 : 0, v1 = 1 - v0; // By Claude (0.50.67)
                        for (int ty = y0; ty <= y1; ty++)
                            for (int tx = x0; tx <= x1; tx++)
                            {
                                Vector2 offset = new Vector2(tx * size.x, ty * size.y);
                                Vector2 a = p.ToTexture(offset - p.HalfSize), b = p.ToTexture(offset + new Vector2(p.HalfSize.x, -p.HalfSize.y));
                                Vector2 c = p.ToTexture(offset + p.HalfSize), d = p.ToTexture(offset + new Vector2(-p.HalfSize.x, p.HalfSize.y));
                                GL.TexCoord2(u0, v0); GL.Vertex3(a.x / w, a.y / h, 0);
                                GL.TexCoord2(u1, v0); GL.Vertex3(b.x / w, b.y / h, 0);
                                GL.TexCoord2(u1, v1); GL.Vertex3(c.x / w, c.y / h, 0);
                                GL.TexCoord2(u0, v1); GL.Vertex3(d.x / w, d.y / h, 0);
                            }
                    }
                    finally { GL.End(); }
                }
                finally { GL.PopMatrix(); }
            }
            finally { RenderTexture.active = previous; GL.sRGBWrite = srgb; }
            string key = (masked ? placementMaskKey : "-") + "|" + p.Center.x + "|" + p.Center.y + "|" + p.ScaleX + "|" + p.ScaleY + "|" + p.Angle + "|" + p.Tile + "|" + p.FlipX + "|" + p.FlipY + "|" + document.GpuRevision + "|" + placementPreview;
            if (key != placementKey)
            {
                placementKey = key; placementOverlayDirty = true;
                if (mode == ClothingMaskMode) DirtyClothingMaskPreview();
            }
        }

        private byte[] skinPlacementBase, skinPlacementPixels;
        private long skinPlacementRevision = -1;
        private Texture2D skinPlacementUpload;
        private IEnumerator<int> skinPlacementRows;
        private PlacementPreviewState skinPlacementState;
        private bool hasSkinPlacementState;

        private long SkinPlacementBytes()
        {
            return (skinPlacementBase == null ? 0L : skinPlacementBase.LongLength) +
                (skinPlacementPixels == null ? 0L : skinPlacementPixels.LongLength) +
                (skinPlacementUpload ? (long)skinPlacementUpload.width * skinPlacementUpload.height * 4 : 0L);
        }

        private void ResetSkinImagePlacement()
        {
            ReleaseSkinGpu(); skinGpuFailure = null;
            if (skinPlacementRows != null) skinPlacementRows.Dispose();
            skinPlacementRows = null;
            skinPlacementBase = skinPlacementPixels = null;
            skinPlacementRevision = -1;
            hasSkinPlacementState = false;
            if (skinPlacementUpload) UnityEngine.Object.Destroy(skinPlacementUpload);
            skinPlacementUpload = null;
        }

        private static void BlendSkinPlacementPixel(byte[] pixels, int at, float red, float green, float blue, byte alpha)
        {
            if (alpha == 0) return;
            float below = pixels[at+3] * (1f - alpha / 255f);
            float combined = alpha + below;
            pixels[at] = TexturePaintDocument.RoundByte((Mathf.RoundToInt(red) * alpha + pixels[at] * below) / combined);
            pixels[at+1] = TexturePaintDocument.RoundByte((Mathf.RoundToInt(green) * alpha + pixels[at+1] * below) / combined);
            pixels[at+2] = TexturePaintDocument.RoundByte((Mathf.RoundToInt(blue) * alpha + pixels[at+2] * below) / combined);
            pixels[at+3] = TexturePaintDocument.RoundByte(combined);
        }

        // KSOX takes straight RGBA. A Sprite blend into an empty render target
        // multiplies RGB by alpha, which the skin shader then applies a second time.
        private void RenderSkinImagePlacement()
        {
            var p = placement;
            bool masked = UpdatePlacementMask();
            int w = document.Width, h = document.Height;
            var state = new PlacementPreviewState {
                Center=p.Center, Angle=p.Angle, ScaleX=p.ScaleX, ScaleY=p.ScaleY,
                Tile=p.Tile, FlipX=p.FlipX, FlipY=p.FlipY, Width=w, Height=h,
                Revision=document.GpuRevision, MaskKey=masked ? placementMaskKey : null,
                Linear=QualitySettings.activeColorSpace == ColorSpace.Linear
            };
            if (DrawSkinGpu(state,masked ? placementMask : null)) return;
            if (skinPlacementRows == null)
            {
                if (hasSkinPlacementState && state.Matches(skinPlacementState) && placementRt && placementRt.IsCreated()) return;
                int length = checked(w * h * 4);
                if (skinPlacementPixels == null || skinPlacementPixels.Length != length)
                {
                    EnsureWorkspaceGrowth((long)length * 3);
                    skinPlacementPixels = new byte[length];
                }
                if (!hasSkinPlacementState || skinPlacementRevision != state.Revision ||
                    w != skinPlacementState.Width || h != skinPlacementState.Height)
                {
                    skinPlacementBase = document.RenderSkinPlacementBase();
                    skinPlacementRevision = state.Revision;
                }
                if (skinPlacementBase == null) Array.Clear(skinPlacementPixels, 0, length);
                else Buffer.BlockCopy(skinPlacementBase, 0, skinPlacementPixels, 0, length);
                skinPlacementState = state;
                hasSkinPlacementState = true;
                skinPlacementRows = RasterizeImageRows(p.Snapshot(), document, 15, masked ? placementMask : null,
                    null, skinPlacementPixels, false, null).GetEnumerator();
            }
            // Finish one coherent transform even during a drag, then pick up the newest.
            long deadline = System.Diagnostics.Stopwatch.GetTimestamp() + System.Diagnostics.Stopwatch.Frequency / 250;
            do
            {
                if (skinPlacementRows.MoveNext()) continue;
                skinPlacementRows.Dispose();
                skinPlacementRows = null;
                if (skinPlacementState.Width != w || skinPlacementState.Height != h || skinPlacementRevision != state.Revision) return;
                if (!skinPlacementUpload || skinPlacementUpload.width != w || skinPlacementUpload.height != h)
                {
                    if (skinPlacementUpload) UnityEngine.Object.Destroy(skinPlacementUpload);
                    skinPlacementUpload = new Texture2D(w,h,TextureFormat.RGBA32,false,false) { hideFlags=HideFlags.HideAndDontSave };
                }
                skinPlacementUpload.LoadRawTextureData(skinPlacementPixels);
                skinPlacementUpload.Apply(false, false);
                EnsurePlacementUploadTarget(w,h);
                var previous = RenderTexture.active;
                bool oldSrgb = GL.sRGBWrite;
                try { GL.sRGBWrite = state.Linear; Graphics.Blit(skinPlacementUpload, placementRt); }
                finally { GL.sRGBWrite = oldSrgb; RenderTexture.active = previous; }
                placementOverlayDirty = true;
                nextReferenceRefresh = 0;
                lastInspect = -1;
                return;
            } while (System.Diagnostics.Stopwatch.GetTimestamp() < deadline);
        }

        // Copies of the image needed to cover the texture when tiling.
        private static void TileRange(ImagePlacement p, int w, int h, out int x0, out int x1, out int y0, out int y1)
        {
            Vector2 size = p.HalfSize * 2;
            float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
            foreach (var corner in new[] { new Vector2(0, 0), new Vector2(w, 0), new Vector2(w, h), new Vector2(0, h) })
            {
                Vector2 local = p.ToLocal(corner);
                minX = Mathf.Min(minX, local.x); maxX = Mathf.Max(maxX, local.x); minY = Mathf.Min(minY, local.y); maxY = Mathf.Max(maxY, local.y);
            }
            x0 = Mathf.FloorToInt(minX / size.x - .5f); x1 = Mathf.CeilToInt(maxX / size.x + .5f);
            y0 = Mathf.FloorToInt(minY / size.y - .5f); y1 = Mathf.CeilToInt(maxY / size.y + .5f);
            if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) > MaxTileCopies) { x0 = x1 = y0 = y1 = 0; }
        }

        private static bool TooManyTiles(ImagePlacement p, int w, int h)
        {
            Vector2 size = p.HalfSize * 2;
            if (size.x < .5f || size.y < .5f) return true;
            float span = Mathf.Sqrt((float)w * w + (float)h * h);
            return (span / size.x + 3) * (span / size.y + 3) > MaxTileCopies;
        }

        // RGB targets blend normally; targets that include transparency use the
        // premultiplied sprite blend so the alpha channel is composited "over".
        // One-channel targets write only their channel (UI shader color mask).
        private Material PlacementMaterial(int bits)
        {
            bool alpha = (bits & 8) != 0 && (bits & 7) == 7;
            if (alpha)
            {
                if (!placementBlend)
                {
                    Shader shader = Shader.Find("Sprites/Default");
                    if (!shader) throw new InvalidOperationException("The image preview shader is unavailable.");
                    placementBlend = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                }
                return placementBlend;
            }
            if (!placementMasked)
            {
                Shader shader = Shader.Find("UI/Default") ?? Shader.Find("Sprites/Default");
                if (!shader) throw new InvalidOperationException("The image preview shader is unavailable.");
                placementMasked = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                // 0.41.1: in this Unity version the UI shader always multiplies alpha
                // by a clip rectangle that only the UI system normally sets; left at
                // zero it hides everything. Open it fully, and draw without depth test.
                placementMasked.SetVector("_ClipRect", new Vector4(-32767f, -32767f, 32767f, 32767f));
                placementMasked.SetFloat("unity_GUIZTestMode", 8f);
            }
            int mask = ((bits & 1) != 0 ? 8 : 0) | ((bits & 2) != 0 ? 4 : 0) | ((bits & 4) != 0 ? 2 : 0) | ((bits & 8) != 0 ? 1 : 0);
            if (placementMasked.HasProperty("_ColorMask")) placementMasked.SetFloat("_ColorMask", mask);
            return placementMasked;
        }

        private static bool SingleChannelBits(int bits) { return bits == 1 || bits == 2 || bits == 4 || bits == 8; }

        private static Texture2D GrayCopy(Color32[] pixels, int width, int height)
        {
            var gray = new Color32[pixels.Length];
            for (int i = 0; i < pixels.Length; i++)
            {
                Color32 c = pixels[i]; byte l = (byte)((c.r * 54 + c.g * 183 + c.b * 19 + 128) >> 8);
                gray[i] = new Color32(l, l, l, c.a);
            }
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            try
            {
                texture.SetPixels32(gray); texture.Apply(false, false);
                return texture;
            }
            catch { UnityEngine.Object.Destroy(texture); throw; }
        }

        // Skin overlay documents are shown by the overlay mod, which needs a
        // finished image: SyncOverlayEdits copies the preview a few times a second.
        private bool PlacementOverlayPreview(TexturePaintDocument doc)
        {
            return PlacementOnModel && placement.Document == doc;
        }

        private void CopyPlacementToOverlay(OverlayEdit edit, int type)
        {
            if (skinGpuHandle != IntPtr.Zero)
            {
                var wanted = OverlaySeams(edit, edit.Document);
                edit.SeamPairs = wanted;
                if (wanted != skinGpuSeams || !placementOverlayDirty) return;
                SkinOverlayBridge.SetPreview(character,type,wanted != null && wanted.Length != 0 ? skinGpuPadded : skinGpuFlat);
                SkinOverlayBridge.Rebuild(character,type);
                edit.Revision = -1;
                placementOverlayDirty = false;
                return;
            }
            uint[] seams = skinPlacementUpload ? OverlaySeams(edit, edit.Document) : null;
            if (!placementOverlayDirty && (!skinPlacementUpload || ReferenceEquals(edit.SeamPairs, seams))) return;
            var doc = edit.Document;
            if (!edit.Texture || edit.Texture.width != doc.Width || edit.Texture.height != doc.Height)
            {
                if (edit.Texture) UnityEngine.Object.Destroy(edit.Texture);
                edit.Texture = new Texture2D(doc.Width, doc.Height, TextureFormat.RGBA32, false, false)
                { name = "Clothing Fit " + OverlayLabel(type), hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
            }
            if (skinPlacementUpload)
            {
                byte[] pixels = skinPlacementUpload.GetRawTextureData();
                if (seams != null && seams.Length != 0)
                    pixels = TexturePaintGpuSeams.ApplyOverEmpty(pixels, seams, out edit.Padded);
                edit.Texture.LoadRawTextureData(pixels);
                edit.Texture.Apply(false, false);
            }
            else
            {
                var previous = RenderTexture.active;
                try { RenderTexture.active = placementRt; edit.Texture.ReadPixels(new Rect(0, 0, doc.Width, doc.Height), 0, 0, false); edit.Texture.Apply(false, false); }
                finally { RenderTexture.active = previous; }
            }
            SkinOverlayBridge.SetPreview(character, type, edit.Texture);
            SkinOverlayBridge.Rebuild(character, type);
            edit.Revision = -1;
            if (skinPlacementUpload) edit.SeamPairs = seams;
            placementOverlayDirty = false;
        }

        // ---- Place: one CPU pass writes the image into a new layer ----

        private void PlaceImage()
        {
            if (!Placing) return;
            if (placement.Projector != null) { StartProjectionApply(); return; } // By Claude (0.50.167)
            if (TransformingLayer) { ApplyLayerTransform(); return; } // By Claude (0.43.15)
            if (Busy || gesture || finishStroke || document.InStroke) throw new InvalidOperationException("Let the current paint operation finish before placing the image.");
            var p = placement;
            if (p.Tile && TooManyTiles(p, document.Width, document.Height)) throw new InvalidOperationException("The image is too small to tile. Make it larger first.");
            if (document.HasDirty) document.RecomposeDirty();
            if (placementInSelection && !PlacementFacesActive && !PlacementColorsActive) throw new InvalidOperationException("The selection is empty. Select faces, brush an area or select colors, or turn off Only inside the selection.");
            bool masked = UpdatePlacementMask(true);
            Dictionary<int,byte[]> tiles;
            if (p.NormalImage)
            {
                RenderNormalPlacement();
                if (normalPreviewTiles == null || normalPreviewRows != null)
                    throw new InvalidOperationException("The normal preview is updating. Place the layer when it is ready.");
                tiles = normalPreviewTiles;
            }
            else tiles = RasterizePlacement(p, document, ChannelBits, masked ? placementMask : null);
            if (tiles.Count == 0 && p.CropToMeshUvs) throw new InvalidOperationException("No image pixels fall inside the mesh UVs and the current placement options. Move the image or change the crop.");
            if (tiles.Count == 0) throw new InvalidOperationException(masked ? "The image does not cover any selected part of the texture. Move it over the selection first." : "The image does not cover any part of the texture. Move it onto the texture first.");
            EnsureWorkspaceGrowth((long)tiles.Count * TexturePaintDocument.TileBytes);
            document.AddImageLayer(p.Name, tiles);
            string name = p.Name;
            EndImagePlacement();
            Message("Placed " + name + " on a new layer. Undo removes it.");
        }

        private static Dictionary<int, byte[]> RasterizePlacement(ImagePlacement p, TexturePaintDocument doc, int bits, byte[] mask)
        {
            var tiles = new Dictionary<int, byte[]>();
            foreach (int row in RasterizeImageRows(p, doc, bits, mask, tiles, null, false, null)) { }
            return tiles;
        }

        private static IEnumerable<int> RasterizeImageRows(ImagePlacement p, TexturePaintDocument doc, int bits,
            byte[] mask, Dictionary<int,byte[]> tiles, byte[] preview, bool linear, Action reserveTile)
        {
            int w = doc.Width, h = doc.Height;
            int columns = (w + TexturePaintDocument.TileSize - 1) / TexturePaintDocument.TileSize;
            int x0, y0, x1, y1;
            p.DestinationBounds(w, h, out x0, out y0, out x1, out y1);
            float r = p.Angle * Mathf.Deg2Rad, cos = Mathf.Cos(r), sin = Mathf.Sin(r);
            float invX = 1f / Mathf.Max(1e-6f, p.ScaleX), invY = 1f / Mathf.Max(1e-6f, p.ScaleY);
            byte[] composite = doc.Composite;
            bool single = SingleChannelBits(bits);
            bool overAlpha = (bits & 8) != 0 && !single;
            bool skinImage = !p.NormalImage && bits == 15 && IsOverlayProperty(doc.Property);
            for (int y = y0; y < y1; y++)
            {
                for (int x = x0; x < x1; x++)
                {
                    if (mask != null && mask[y * w + x] == 0) continue;
                    Vector2 uv = p.ImageCoordinate(x + .5f - p.Center.x, y + .5f - p.Center.y, cos, sin, invX, invY);
                    float alpha, red, green, blue;
                    if (!p.Sample(uv.x, uv.y, out red, out green, out blue, out alpha)) continue;
                    byte coverage = (byte)Mathf.Clamp(Mathf.RoundToInt(alpha * 255), 0, 255);
                    if (skinImage && coverage == 0) continue;
                    if (tiles == null)
                    {
                        BlendSkinPlacementPixel(preview, (y * w + x) * 4, red, green, blue, coverage);
                        continue;
                    }
                    int key = (y / TexturePaintDocument.TileSize) * columns + x / TexturePaintDocument.TileSize;
                    byte[] tile;
                    if (!tiles.TryGetValue(key, out tile)) { if (reserveTile != null) reserveTile(); tile = new byte[TexturePaintDocument.TileBytes]; tiles.Add(key, tile); }
                    int at = ((y % TexturePaintDocument.TileSize) * TexturePaintDocument.TileSize + x % TexturePaintDocument.TileSize) * 8;
                    if (p.NormalImage)
                    {
                        if (mask != null) coverage = (byte)((coverage * mask[y * w + x] + 127) / 255);
                        NormalLayerImage.Store(tile, at, red, green, coverage, cos, sin, p.FlipX, p.FlipY, linear);
                        if (preview != null)
                        {
                            int k = (y * w + x) * 4;
                            preview[k + 1] = (byte)((tile[at + 1] * coverage + preview[k + 1] * (255 - coverage) + 127) / 255);
                            preview[k + 3] = (byte)((tile[at + 3] * coverage + preview[k + 3] * (255 - coverage) + 127) / 255);
                        }
                        continue;
                    }
                    if (single)
                    {
                        int channel = bits == 1 ? 0 : bits == 2 ? 1 : bits == 4 ? 2 : 3;
                        tile[at + channel] = (byte)Mathf.Clamp(Mathf.RoundToInt(red * .2126f + green * .7152f + blue * .0722f), 0, 255);
                        tile[at + 4 + channel] = coverage;
                        continue;
                    }
                    tile[at] = (byte)Mathf.Clamp(Mathf.RoundToInt(red), 0, 255);
                    tile[at + 1] = (byte)Mathf.Clamp(Mathf.RoundToInt(green), 0, 255);
                    tile[at + 2] = (byte)Mathf.Clamp(Mathf.RoundToInt(blue), 0, 255);
                    byte colorCoverage = coverage;
                    if (overAlpha)
                    {
                        // "Over" compositing: the result keeps the image's own colors
                        // even where the texture below is partly transparent.
                        float below = composite[(y * w + x) * 4 + 3] / 255f;
                        float result = alpha + below * (1 - alpha);
                        colorCoverage = (byte)Mathf.Clamp(Mathf.RoundToInt(result <= 0 ? 0 : alpha / result * 255), 0, 255);
                        tile[at + 3] = 255; tile[at + 7] = coverage;
                    }
                    if ((bits & 1) != 0) tile[at + 4] = colorCoverage;
                    if ((bits & 2) != 0) tile[at + 5] = colorCoverage;
                    if ((bits & 4) != 0) tile[at + 6] = colorCoverage;
                }
                if (p.NormalImage || tiles == null) yield return y;
            }
            if (tiles == null) yield break;
            // A tile can end up empty when only rounded-away pixels touched it.
            var empty = new List<int>();
            foreach (var pair in tiles)
            {
                bool any = false; byte[] tile = pair.Value;
                for (int i = 0; i < tile.Length && !any; i += 8) any = tile[i + 4] != 0 || tile[i + 5] != 0 || tile[i + 6] != 0 || tile[i + 7] != 0;
                if (!any) empty.Add(pair.Key);
            }
            foreach (int key in empty) tiles.Remove(key);
        }

        // ---- 2D view: dragging, handles and keys ----

        private Vector2 PlacementScreen(Vector2 texture, Rect image)
        {
            return new Vector2(image.x + texture.x / document.Width * image.width, image.y + (1 - texture.y / document.Height) * image.height);
        }

        private Vector2 PlacementTexture(Vector2 screen, Rect image)
        {
            Vector2 uv = InspectionUv(screen, image);
            return new Vector2(uv.x * document.Width, uv.y * document.Height);
        }

        private Vector2[] PlacementCorners(Rect image)
        {
            Vector2 half = placement.HalfSize;
            return new[] {
                PlacementScreen(placement.ToTexture(new Vector2(-half.x, -half.y)), image), PlacementScreen(placement.ToTexture(new Vector2(half.x, -half.y)), image),
                PlacementScreen(placement.ToTexture(new Vector2(half.x, half.y)), image), PlacementScreen(placement.ToTexture(new Vector2(-half.x, half.y)), image) };
        }

        private Vector2 PlacementRotateHandle(Rect image)
        {
            Vector2 center = PlacementScreen(placement.Center, image);
            Vector2 top = PlacementScreen(placement.ToTexture(new Vector2(0, placement.HalfSize.y)), image);
            Vector2 direction = top - center;
            if (direction.sqrMagnitude < 1e-4f) direction = new Vector2(0, -1); else direction.Normalize();
            return top + direction * 24;
        }

        private void HandlePlacementInput(Rect viewport, Rect image, Event e, int control)
        {
            if (!Placing || placement.Projector != null) return; // By Claude (0.50.167): a projection moves on the model
            if (placementDrag != 0 && GUIUtility.hotControl == placementControl)
            {
                if (e.rawType == EventType.MouseUp && e.button == 0) { placementDrag = 0; GUIUtility.hotControl = 0; placementControl = 0; e.Use(); return; }
                if (e.type == EventType.MouseDrag) { DragPlacement(PlacementTexture(e.mousePosition, image), e.shift); e.Use(); }
                return;
            }
            if (!GUI.enabled || e.type != EventType.MouseDown || e.button != 0 || e.alt || GUIUtility.hotControl != 0 || !viewport.Contains(e.mousePosition)) return;
            GUIUtility.keyboardControl = 0;
            Vector2 mouse = e.mousePosition, pointer = PlacementTexture(mouse, image);
            var corners = PlacementCorners(image);
            placementDrag = 1;
            if ((mouse - PlacementRotateHandle(image)).sqrMagnitude <= 81) placementDrag = 3;
            else for (int i = 0; i < 4; i++) if ((mouse - corners[i]).sqrMagnitude <= 64) { placementDrag = 2; break; }
            placementGrab = pointer; placementStartCenter = placement.Center;
            placementStartX = placement.ScaleX; placementStartY = placement.ScaleY; placementStartAngle = placement.Angle;
            placementStartLocal = placement.ToLocal(pointer);
            Vector2 fromCenter = pointer - placement.Center;
            placementGrabAngle = Mathf.Atan2(fromCenter.y, fromCenter.x) * Mathf.Rad2Deg;
            placementControl = control; GUIUtility.hotControl = control;
            e.Use();
        }

        private void DragPlacement(Vector2 pointer, bool shift)
        {
            var p = placement;
            if (placementDrag == 1) p.Center = placementStartCenter + pointer - placementGrab;
            else if (placementDrag == 2)
            {
                Vector2 local = p.ToLocal(pointer);
                if (shift)
                {
                    float start = placementStartLocal.magnitude;
                    float factor = start < 1e-3f ? 1 : local.magnitude / start;
                    p.ScaleX = ClampScale(placementStartX * factor); p.ScaleY = ClampScale(placementStartY * factor);
                }
                else { p.ScaleX = ClampScale(Mathf.Abs(local.x) * 2 / p.Width); p.ScaleY = ClampScale(Mathf.Abs(local.y) * 2 / p.Height); }
            }
            else if (placementDrag == 3)
            {
                Vector2 fromCenter = pointer - p.Center;
                float angle = placementStartAngle + Mathf.Atan2(fromCenter.y, fromCenter.x) * Mathf.Rad2Deg - placementGrabAngle;
                if (shift) angle = Mathf.Round(angle / 15f) * 15f;
                p.Angle = NormalizeAngle(angle);
            }
        }

        private static float ClampScale(float value) { return Mathf.Clamp(value, .01f, 100f); }
        private static float NormalizeAngle(float angle)
        {
            angle %= 360f; if (angle > 180f) angle -= 360f; if (angle <= -180f) angle += 360f;
            return Mathf.Abs(angle) < .005f ? 0 : angle;
        }

        private void DrawPlacementOverlay(Rect viewport, Rect image, Event e)
        {
            if (!Placing || placement.Projector != null || e.type != EventType.Repaint) return; // By Claude (0.50.167)
            Vector2 pointer = e.mousePosition;
            GUI.BeginGroup(viewport);
            try
            {
                Vector2 offset = viewport.position;
                Rect clip = new Rect(0,0,viewport.width,viewport.height);
                var corners = PlacementCorners(image);
                Color edge = new Color(1f, .67f, .26f, 1f), shade = new Color(0, 0, 0, .75f);
                for (int i = 0; i < 4; i++)
                {
                    Vector2 a = corners[i] - offset, b = corners[(i + 1) % 4] - offset;
                    DrawClippedPreviewLine(clip,a + Vector2.one,b + Vector2.one,shade,1);
                    DrawClippedPreviewLine(clip,a,b,edge,1);
                }
                Vector2 top = PlacementScreen(placement.ToTexture(new Vector2(0, placement.HalfSize.y)), image) - offset;
                Vector2 handle = PlacementRotateHandle(image) - offset;
                DrawClippedPreviewLine(clip,top,handle,edge,1);
                for (int i = 0; i < 4; i++) DrawPlacementSquare(corners[i] - offset, edge);
                Vector2 last = handle + new Vector2(6, 0);
                for (int i = 1; i <= 24; i++)
                {
                    float angle = i * Mathf.PI * 2 / 24; Vector2 next = handle + new Vector2(6 * Mathf.Cos(angle), 6 * Mathf.Sin(angle));
                    DrawClippedPreviewLine(clip,last,next,edge,2); last = next;
                }
                if (viewport.Contains(pointer) && !picker.IsOpen && !HasPendingConfirmation)
                {
                    if (InspectionPanning)
                        ToolCursorBadge.Draw(pointer - offset, new Rect(0, 0, viewport.width, viewport.height), ToolCursorKind.DragHeld);
                    else if ((placementDrag != 0 && GUIUtility.hotControl == placementControl) ||
                        (GUI.enabled && !e.alt && GUIUtility.hotControl == 0))
                    {
                        int action = GUIUtility.hotControl == placementControl ? placementDrag : 0;
                        if (action == 0)
                        {
                            // Use the same hit areas and priority as mouse-down.
                            action = 1;
                            if ((pointer - offset - handle).sqrMagnitude <= 81) action = 3;
                            else for (int i = 0; i < 4; i++)
                                if ((pointer - corners[i]).sqrMagnitude <= 64) { action = 2; break; }
                        }
                        ToolCursorBadge.Draw(pointer - offset, new Rect(0, 0, viewport.width, viewport.height), action == 3 ? ToolCursorKind.Rotate :
                            action == 2 ? ToolCursorKind.Scale : ToolCursorKind.Move);
                    }
                }
            }
            finally { GUI.EndGroup(); }
        }

        private static void DrawPlacementSquare(Vector2 at, Color color)
        {
            Color before = GUI.color;
            GUI.color = new Color(0, 0, 0, .8f); GUI.DrawTexture(new Rect(at.x - 5, at.y - 5, 10, 10), Texture2D.whiteTexture);
            GUI.color = color; GUI.DrawTexture(new Rect(at.x - 4, at.y - 4, 8, 8), Texture2D.whiteTexture);
            GUI.color = before;
        }

        // Enter places, Backspace cancels (By Claude 0.43.68; was Escape), unless a text field has focus.
        private bool HandlePlacementKeys(Event e)
        {
            if (!Placing || e.type != EventType.KeyDown || GUIUtility.keyboardControl != 0) return false;
            if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) { placementRequest = RequestPlace; e.Use(); return true; }
            if (e.keyCode == KeyCode.Backspace) { placementRequest = RequestCancel; e.Use(); return true; }
            return false;
        }

        // ---- Controls (shown above 2D view while placing) ----

        // By Claude (0.50.141): two columns. The left card shapes the image (position, size, angle and
        // flips); the right column holds what changes the result and what only changes the view.
        // Place (or Apply), Reset and Cancel run across the bottom. Same controls and hover texts as before.
        // 0.50.142: a large maximum lets the columns fill the panel (a minimum alone also capped them).
        private static readonly GUILayoutOption[] PlacementShapeColumn = { GUILayout.MinWidth(250), GUILayout.MaxWidth(10000), GUILayout.ExpandWidth(true) };
        private static readonly GUILayoutOption[] PlacementOptionsColumn = { GUILayout.MinWidth(200), GUILayout.MaxWidth(10000), GUILayout.ExpandWidth(true) };
        private static readonly GUILayoutOption[] PlacementAxis = { GUILayout.Width(18), GUILayout.ExpandHeight(true) };

        private void DrawImagePlacement(UiTheme theme)
        {
            if (!Placing) return;
            HandlePlacementKeys(Event.current);
            var p = placement;
            if (p.Projector != null) { DrawProjectionPlacement(theme, p); return; } // By Claude (0.50.167)
            theme.PrepareCardStyles();
            theme.PrepareBakeStyles();
            GUILayout.BeginVertical(theme.MeshPanel);
            bool transforming = p.TransformLayer != null;
            GUILayout.BeginHorizontal();
            GUILayout.Label(transforming ? "Transform layer" : "Place image", theme.Heading, GUILayout.ExpandWidth(false));
            GUILayout.Label(p.Name + " · " + p.Width + " × " + p.Height + " px", theme.CardNote);
            GUILayout.EndHorizontal();
            if (scrollToPlacement && Event.current.type == EventType.Repaint) { GUI.ScrollTo(GUILayoutUtility.GetLastRect()); scrollToPlacement = false; }

            GUILayout.BeginHorizontal(GUILayout.ExpandWidth(true));
            // ---- Left: shape the image ----
            GUILayout.BeginVertical(theme.UvCard, PlacementShapeColumn);
            GUILayout.Label(new GUIContent("Position", "Center of the image on the texture, in texture pixels from the bottom-left corner."), theme.CardHeading);
            GUILayout.BeginHorizontal();
            GUILayout.Label("X", theme.CardAxis, PlacementAxis);
            p.Center.x = NumberField(placeX, p.Center.x, "F0", 62);
            GUILayout.Label("Y", theme.CardAxis, PlacementAxis);
            p.Center.y = NumberField(placeY, p.Center.y, "F0", 62);
            GUILayout.Label("px", theme.CardAxis, PlacementAxis);
            if (GUILayout.Button(new GUIContent("Center", theme.CardCenterIcon, "Move the image to the middle of the texture."), theme.CardButton, GUILayout.Width(92)))
                p.Center = new Vector2(document.Width * .5f, document.Height * .5f);
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();

            GUILayout.Label(new GUIContent("Size %", "Width and height as a percentage of the image's own pixel size."), theme.CardHeading);
            GUILayout.BeginHorizontal();
            GUILayout.Label("W", theme.CardAxis, PlacementAxis);
            p.ScaleX = ClampScale(NumberField(placeW, p.ScaleX * 100, "F1", 62) / 100f);
            GUILayout.Label("H", theme.CardAxis, PlacementAxis);
            p.ScaleY = ClampScale(NumberField(placeH, p.ScaleY * 100, "F1", 62) / 100f);
            GUILayout.Label("%", theme.CardAxis, PlacementAxis);
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent("Both", "Drag to make the image larger or smaller while keeping its proportions, from 1% to 10,000% of its own pixel size."), theme.CardAxis, GUILayout.Width(40), GUILayout.ExpandHeight(true));
            float uniform = Mathf.Sqrt(p.ScaleX * p.ScaleY);
            float slider = GUILayout.HorizontalSlider(Mathf.Log10(uniform), -2f, 2f);
            if (Mathf.Abs(slider - Mathf.Log10(uniform)) > 1e-4f)
            {
                float factor = Mathf.Pow(10, slider) / uniform;
                p.ScaleX = ClampScale(p.ScaleX * factor); p.ScaleY = ClampScale(p.ScaleY * factor);
            }
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent("Original size", "Show the image at its own pixel size (100%), without changing its position or angle."), theme.CardButton))
                p.ScaleX = p.ScaleY = 1;
            if (GUILayout.Button(new GUIContent("Fit texture", "Make the image as large as possible inside the texture, keeping its proportions, centered and straight."), theme.CardButton))
            {
                float fit = Mathf.Min((float)document.Width / p.Width, (float)document.Height / p.Height);
                p.ScaleX = p.ScaleY = ClampScale(fit); p.Angle = 0; p.Center = new Vector2(document.Width * .5f, document.Height * .5f);
            }
            if (GUILayout.Button(new GUIContent("Stretch to texture", "Cover the whole texture exactly, even if the image's proportions change. Useful for images made from a UV template."), theme.CardButton))
            {
                p.ScaleX = ClampScale((float)document.Width / p.Width); p.ScaleY = ClampScale((float)document.Height / p.Height);
                p.Angle = 0; p.Center = new Vector2(document.Width * .5f, document.Height * .5f);
            }
            GUILayout.EndHorizontal();

            GUILayout.Label(new GUIContent("Angle °", "Rotation of the image, counterclockwise."), theme.CardHeading);
            GUILayout.BeginHorizontal();
            float angle = GUILayout.HorizontalSlider(p.Angle, -180f, 180f);
            if (angle != p.Angle) p.Angle = NormalizeAngle(angle);
            p.Angle = NormalizeAngle(NumberField(placeAngle, p.Angle, "F1", 62));
            if (GUILayout.Button(new GUIContent("0°", "Straighten the image."), theme.CardButton, GUILayout.Width(44))) p.Angle = 0;
            GUILayout.EndHorizontal();

            // By Claude (0.50.67): mirror the moving image around its own center, then line it up by eye.
            string what = transforming ? "layer's paint" : "image";
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent("Flip ↔", "Mirror the " + what + " left to right around its own center. Size, angle and position still apply, so you can then move it into place by eye. Click again to undo the flip."),
                p.FlipX ? theme.CardOn : theme.CardButton)) p.FlipX = !p.FlipX;
            if (GUILayout.Button(new GUIContent("Flip ↕", "Mirror the " + what + " top to bottom around its own center. Size, angle and position still apply. Click again to undo the flip."),
                p.FlipY ? theme.CardOn : theme.CardButton)) p.FlipY = !p.FlipY;
            bool flipped = p.FlipX || p.FlipY, flipsEnabled = GUI.enabled;
            GUI.enabled = flipsEnabled && flipped;
            if (GUILayout.Button(new GUIContent("Reset flips", flipped ? "Turn both flips off. Position, size and angle stay as they are." : "Nothing is flipped."), theme.CardButton)) p.FlipX = p.FlipY = false;
            GUI.enabled = flipsEnabled;
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();

            // ---- Right: what it does, and how you see it ----
            GUILayout.BeginVertical(PlacementOptionsColumn);
            GUILayout.BeginVertical(theme.UvCard);
            GUILayout.Label(new GUIContent("Result", transforming ? "These options change what Apply does to the layer." : "These options change what is placed on the texture."), theme.CardHeading);
            bool tile = GUILayout.Toggle(p.Tile, new GUIContent("Tile across the texture", "Repeat the image in every direction to cover the whole texture, like a fabric pattern. Position, size and angle still apply."));
            if (tile != p.Tile)
            {
                if (tile && TooManyTiles(p, document.Width, document.Height)) placementStatus = "The image is too small to tile. Make it larger first.";
                else { p.Tile = tile; placementStatus = ""; }
            }
            bool selectionReady = PlacementFacesActive || PlacementColorsActive;
            bool enabledBefore = GUI.enabled;
            GUI.enabled = enabledBefore && (HasPlacementUvs || p.CropToMeshUvs);
            bool crop = GUILayout.Toggle(p.CropToMeshUvs, new GUIContent("Crop to mesh UVs", HasPlacementUvs
                ? "Keep only pixels inside this mesh's UV islands for the active material. The preview shows the crop. Apply or Place commits it, and Undo restores the previous state."
                : "Choose a mesh and material with usable UVs to crop the layer."));
            if (crop != p.CropToMeshUvs) { p.CropToMeshUvs = crop; placementMaskKey = null; placementOverlayDirty = true; }
            GUI.enabled = enabledBefore && (selectionReady || placementInSelection);
            GUIContent selectionOption = transforming
                ? new GUIContent("Crop to selection", selectionReady
                    ? "Keep only the transformed pixels inside the current selection. Moving or tiling the layer leaves the selection in place. Apply trims this layer and Undo restores it."
                    : "Select faces, brush an area or select colors to crop this layer.")
                : new GUIContent("Only inside the selection", selectionReady
                    ? "Show and place the image only on the current selection: the selected faces and/or the area from Brush selection or Select by color. When both exist, only their overlap is used. Parts outside it are left unchanged."
                    : "Select faces, brush an area or select colors first. The image is then shown and placed only inside that selection.");
            bool inside = GUILayout.Toggle(placementInSelection, selectionOption);
            GUI.enabled = enabledBefore;
            if (inside != placementInSelection) { placementInSelection = inside; placementMaskKey = null; placementOverlayDirty = true; }
            if (placementInSelection && !selectionReady) GUILayout.Label(transforming
                ? "Make a selection or turn off Crop to selection to apply the transform."
                : "The selection is empty, so nothing would be placed. Select faces, brush an area or select colors, or turn this off.", theme.MeshDetail);
            else if (placementInSelection) GUILayout.Label(transforming
                ? "Apply removes everything on this layer outside the selection. Undo restores it."
                : "With the Select tool (S) you can keep adding or removing faces and colors on the model; the image follows the selection.", theme.MeshDetail);
            if (SingleChannelBits(ChannelBits)) GUILayout.Label("This target edits one channel, so the image's brightness is used and its transparency sets how strongly it is applied.", theme.MeshDetail);
            GUILayout.EndVertical();

            GUILayout.BeginVertical(theme.UvCard);
            GUILayout.Label(new GUIContent("View only", "These only change what you see while lining the image up. The result is the same either way."), theme.CardHeading);
            bool show = GUILayout.Toggle(placementPreview, new GUIContent("Preview on model", "Show the image on the character while you place it. Turn off to compare with the texture as it is now."));
            if (show != placementPreview)
            {
                placementPreview = show;
                foreach (var edit in overlayEdits.Values) if (edit.Document == document) edit.Revision = -1;
                placementOverlayDirty = true;
                if (previewEnabled) ApplyPreview();
            }
            const string seeThroughHint = "Fade the moving image in 2D view so you can see what is under it while you line it up. This only changes the 2D view: the model and the result are not faded.";
            GUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent("See-through %", seeThroughHint), theme.CardAxis, GUILayout.ExpandWidth(false), GUILayout.ExpandHeight(true));
            GUILayout.FlexibleSpace();
            placementSeeThrough = Mathf.Clamp(NumberField(placeSeeThrough, placementSeeThrough * 100f, "F0", 52), 0f, 90f) / 100f;
            if (GUILayout.Button(new GUIContent("0%", "Show the moving image fully again."), theme.CardButton, GUILayout.Width(44))) placementSeeThrough = 0;
            GUILayout.EndHorizontal();
            float fade = GUILayout.HorizontalSlider(placementSeeThrough * 100f, 0f, 90f);
            if (Mathf.Abs(fade - placementSeeThrough * 100f) > .01f) placementSeeThrough = Mathf.Clamp(fade, 0f, 90f) / 100f;
            DrawPlacementGridOptions(theme); // By Claude (0.50.219)
            if (ViewingOverlay) GUILayout.Label("The skin overlay on the model refreshes a few times per second while you adjust the image.", theme.MeshDetail);
            GUILayout.EndVertical();

            GUILayout.Label(new GUIContent("Drag in 2D view to move. Drag a corner to resize (Shift keeps proportions) and the round handle to rotate (Shift snaps to 15°). Nothing changes until you press " + (transforming ? "Apply." : "Place."),
                "The pointer icon shows what dragging will do: four-way arrows move, diagonal arrows resize, and the curved arrow rotates. Once you start dragging, the icon follows that operation until you release."), theme.CardNote);
            if (!string.IsNullOrEmpty(placementStatus)) GUILayout.Label(placementStatus, theme.MeshDetail);
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();

            // ---- Bottom: commit, reset or close ----
            GUILayout.Space(4);
            GUILayout.BeginHorizontal();
            bool available = GUI.enabled;
            GUI.enabled = available && !Busy && !gesture && !finishStroke && (!placementInSelection || selectionReady) &&
                (!p.NormalImage || (normalPreviewRows == null && normalPreviewTiles != null));
            bool place = transforming
                ? GUILayout.Button(new GUIContent("Apply   Enter", "Change the layer to what is shown. Undo puts it back. Enter also applies it."), GUI.enabled ? theme.CardPlace : theme.CardButton, GUILayout.ExpandWidth(true))
                : GUILayout.Button(new GUIContent("Place on new layer   Enter", "Put the image on a new layer above the others, exactly as shown. Undo removes it. Enter also places it."), GUI.enabled ? theme.CardPlace : theme.CardButton, GUILayout.ExpandWidth(true));
            GUI.enabled = available;
            bool reset = GUILayout.Button(new GUIContent("Reset", transforming ? "Back to where the layer was, at its own size, straight and not flipped." : "Back to the original size, centered, straight and not flipped."), theme.CardButton, GUILayout.Width(110));
            bool cancel = GUILayout.Button(new GUIContent("Cancel   Backspace", transforming ? "Close without changing the layer. Backspace also cancels." : "Close without placing the image. The texture is unchanged. Backspace also cancels."), theme.CardCancel, GUILayout.Width(170));
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();

            if (reset) { p.ScaleX = p.ScaleY = 1; p.Angle = 0; p.Center = p.Home; p.FlipX = p.FlipY = false; }
            if (place) placementRequest = RequestPlace;
            else if (cancel) placementRequest = RequestCancel;
        }

        private static float NumberField(NumberBox box, float value, string format, float width)
        {
            if (float.IsNaN(box.Shown) || Mathf.Abs(box.Shown - value) > .0005f * Mathf.Max(1f, Mathf.Abs(value))) { box.Text = value.ToString(format, CultureInfo.InvariantCulture); box.Shown = value; }
            string text = GUILayout.TextField(box.Text, 12, GUILayout.Width(width));
            if (text == box.Text) return value;
            box.Text = text;
            float parsed;
            if ((float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) || float.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out parsed)) &&
                !float.IsNaN(parsed) && !float.IsInfinity(parsed))
            { box.Shown = parsed; return parsed; }
            return value;
        }
    }
}

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintDocument
    {
        // By Claude (0.41.0). Adds a placed image as a new normal layer on top,
        // as one Undo step. A linked overtex1 stack receives a matching empty layer.
        internal void AddImageLayer(string name, Dictionary<int, byte[]> tiles)
        {
            if (tiles == null || tiles.Count == 0) throw new InvalidOperationException("The image does not cover any part of the texture.");
            if (InStroke) throw new InvalidOperationException("Finish the current paint stroke before placing the image.");
            if (Layers.Count >= MaxLayers || (Companion != null && Companion.Layers.Count >= MaxLayers))
                throw new InvalidOperationException("Each texture supports up to 16 painting layers.");
            if (LayerBytes(Layers) + (long)tiles.Count * TileBytes > MaxEditableBytes)
                throw new InvalidOperationException("Placing this image would exceed the 256 MB editable-paint limit. Your layers have been kept.");
            Structural(delegate
            {
                var layer = new TexturePaintLayer(name) { Imported = true };
                foreach (var pair in tiles) layer.Tiles.Add(pair.Key, pair.Value);
                layer.ContentPixels = -1;
                Layers.Add(layer); ActiveLayer = Layers.Count - 1;
                if (Companion != null) Companion.Structural(delegate
                {
                    Companion.Layers.Add(layer.EmptyCompanion());
                    Companion.ActiveLayer = Companion.Layers.Count - 1;
                }, false);
            });
        }
    }
}

namespace ClothingFitPreview
{
    // By Claude (0.41.2). "Only inside the selection" for image placement, and the
    // preview on other meshes that share the texture.
    internal sealed partial class TexturePaintingPanel
    {
        private bool placementInSelection;
        private byte[] placementMask;
        private string placementMaskKey;
        private Texture2D placementMaskTexture;
        private Material placementMaskWriter, placementStencil;
        private float nextPlacementMask;
        private Vector2[] placementMaskUvs;
        private string placementGeometryKey; // By Claude (0.50.111)
        private int[] placementMaskTriangles;
        private Vector2 placementMaskScale, placementMaskOffset;
        private bool placementMaskRepeat;

        private bool HasPlacementUvs
        {
            get { foreach (var s in PlacementSurfaces) if (HasUsableUvs(s)) return true; return false; } // By Claude (0.50.111): any checked mesh on this texture
        }

        private bool PlacementFacesActive { get { if (!TransformingLayer && !restrict) return false; foreach (var s in PlacementSurfaces) if (s.SelectedFaces.Count > 0) return true; return false; } }
        private bool PlacementColorsActive { get { return document != null && (TransformingLayer || document.ColorSelectionEnabled) && document.ColorSelectionCount > 0; } }

        // The same mask clips both the preview and the pixels committed to the layer.
        // UV geometry is stable while the image moves. Selection changes can also invalidate it.
        private bool UpdatePlacementMask(bool committing = false)
        {
            if (!Placing || (!placement.CropToMeshUvs && !placementInSelection)) return false;
            bool crop = placement.CropToMeshUvs;
            if (crop && !HasPlacementUvs) throw new InvalidOperationException("The mesh UVs for this crop are no longer available.");
            bool faces = placementInSelection && PlacementFacesActive;
            bool colors = placementInSelection && PlacementColorsActive;
            bool usesGeometry = crop || faces;
            // By Claude (0.50.111): the crop and selected faces come from every checked mesh on this texture.
            var sources = PlacementSurfaces;
            string geometry = usesGeometry ? PlacementGeometryKey(sources) : "";
            bool sameGeometry = !usesGeometry || geometry == placementGeometryKey;
            int faceCount = 0; foreach (var s in sources) faceCount += s.SelectedFaces.Count;
            int w = document.Width, h = document.Height;
            string key = (crop ? "uv" : "") + (placementInSelection ? "|selection" : "") +
                (faces ? "|f" + faceCount : "") +
                (colors ? "|c" + document.ColorSelectionMask.GetHashCode() + ":" + document.SelectionRevision + ":" + document.ColorSelectionCount : "") + "|" + w + "x" + h +
                (usesGeometry ? "|g" + geometry : ""); // By Claude (0.50.111): the meshes used for the crop are part of the mask
            bool cached = sameGeometry && placementMaskKey != null && placementMask != null && placementMaskTexture;
            // During face selection the set can change without its count changing.
            if (cached && !committing && Time.realtimeSinceStartup < nextPlacementMask) return true;
            if (faces) foreach (var s in sources) key += "|" + FormSelectionKey(s, document);
            nextPlacementMask = Time.realtimeSinceStartup + .1f;
            if (cached && key == placementMaskKey && (!committing || !placementInSelection)) return true;
            byte[] mask;
            if (placementInSelection && !faces && !colors) mask = new byte[w * h];
            else if (crop)
            {
                EnsureWorkspaceGrowth(3L * w * h);
                mask = PlacementUvMask(sources, w, h, faces, colors ? document.ColorSelectionMask : null);
            }
            else mask = SelectionPixelMask(faces, colors);
            if (usesGeometry && surface != null)
            {
                placementGeometryKey = geometry;
                placementMaskUvs = surface.UV; placementMaskTriangles = surface.Triangles;
                placementMaskScale = surface.Scale; placementMaskOffset = surface.Offset; placementMaskRepeat = surface.Repeat;
            }
            placementOverlayDirty = true;
            if (!placementMaskTexture || placementMaskTexture.width != w || placementMaskTexture.height != h)
            {
                if (placementMaskTexture) UnityEngine.Object.Destroy(placementMaskTexture);
                placementMaskTexture = new Texture2D(w, h, TextureFormat.Alpha8, false, true)
                { name = "Clothing Fit placement selection", hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            }
            placementMaskTexture.LoadRawTextureData(mask); placementMaskTexture.Apply(false, false);
            placementMask = mask; placementMaskKey = key;
            return true;
        }

        // Use the same texel centers as 3D painting. Holes stay empty, and repeated
        // triangles wrap across the texture boundary without joining separate islands.
        private static byte[] PlacementUvMask(List<TexturePaintSurface> sources, int w, int h, bool selectedFacesOnly, byte[] pixelSelection)
        {
            var inside = new bool[checked(w * h)];
            long work = 0;
            foreach (var source in sources) // By Claude (0.50.111): the union of the meshes' UV islands
            {
            if (!HasUsableUvs(source)) continue;
            var indices = source.Triangles;
            for (int t = 0; t < indices.Length; t += 3)
            {
                if (selectedFacesOnly && !source.SelectedFaces.Contains(source.SourceFaces == null ? t / 3 : source.SourceFaces[t / 3])) continue;
                Vector2 a = Vector2.Scale(source.UV[indices[t]], source.Scale) + source.Offset;
                Vector2 b = Vector2.Scale(source.UV[indices[t + 1]], source.Scale) + source.Offset;
                Vector2 c = Vector2.Scale(source.UV[indices[t + 2]], source.Scale) + source.Offset;
                TexturePaintGpuSeams.CoverCenters(inside, w, h, a.x, a.y, b.x, b.y, c.x, c.y, source.Repeat, ref work);
            }
            }
            var mask = new byte[inside.Length];
            for (int i = 0; i < mask.Length; i++)
                if (inside[i] && (pixelSelection == null || pixelSelection[i] != 0)) mask[i] = 255;
            return mask;
        }

        // By Claude (0.50.68): one byte per texture pixel (255 = selected) from the selected faces
        // and/or the pixel selection (Brush selection, Select by color); both = their overlap.
        private byte[] SelectionPixelMask(bool faces, bool colors)
        {
            int w = document.Width, h = document.Height;
            var mask = new byte[w * h];
            if (faces) { foreach (var s in PlacementSurfaces) if (s.SelectedFaces.Count > 0) RasterizeSelectedFaces(s, w, h, mask); } // By Claude (0.50.111)
            else for (int i = 0; i < mask.Length; i++) mask[i] = 255;
            if (colors)
            {
                byte[] selected = document.ColorSelectionMask;
                for (int i = 0; i < mask.Length; i++) if (selected[i] == 0) mask[i] = 0;
            }
            return mask;
        }

        // Same coverage rule as Fill: a pixel belongs to a selected face when its
        // center lies inside the face's UV triangle (with the material tiling).
        private static void RasterizeSelectedFaces(TexturePaintSurface source, int w, int h, byte[] mask)
        {
            Vector2[] uv = source.UV; int[] triangles = source.Triangles;
            for (int face = 0; face < triangles.Length / 3; face++)
            {
                if (!source.SelectedFaces.Contains(source.SourceFaces == null ? face : source.SourceFaces[face])) continue;
                int t = face * 3;
                Vector2 a = Vector2.Scale(uv[triangles[t]], source.Scale) + source.Offset;
                Vector2 b = Vector2.Scale(uv[triangles[t + 1]], source.Scale) + source.Offset;
                Vector2 c = Vector2.Scale(uv[triangles[t + 2]], source.Scale) + source.Offset;
                float det = (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
                if (Mathf.Abs(det) < 1e-12f || float.IsNaN(det) || float.IsInfinity(det)) continue;
                int x0 = Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x)) * w), x1 = Mathf.CeilToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x)) * w);
                int y0 = Mathf.FloorToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y)) * h), y1 = Mathf.CeilToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y)) * h);
                if (((long)x1 - x0 + 1) * ((long)y1 - y0 + 1) > 32000000) throw new InvalidOperationException("Reduce repeated texture tiling before using the selection here.");
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        if (!source.Repeat && (x < 0 || y < 0 || x >= w || y >= h)) continue;
                        float px = (x + .5f) / w, py = (y + .5f) / h;
                        float v = ((px - a.x) * (c.y - a.y) - (py - a.y) * (c.x - a.x)) / det;
                        float u = ((b.x - a.x) * (py - a.y) - (b.y - a.y) * (px - a.x)) / det;
                        if (v < 0 || u < 0 || v + u > 1) continue;
                        int mx = x % w; if (mx < 0) mx += w;
                        int my = y % h; if (my < 0) my += h;
                        mask[my * w + mx] = 255;
                    }
            }
        }

        private Material UiMaterial(string name)
        {
            Shader shader = Shader.Find("UI/Default");
            if (!shader) throw new InvalidOperationException("The crop preview shader is unavailable. Turn off the crop options to keep previewing.");
            var material = new Material(shader) { name = name, hideFlags = HideFlags.HideAndDontSave };
            material.SetVector("_ClipRect", new Vector4(-32767f, -32767f, 32767f, 32767f));
            material.SetFloat("unity_GUIZTestMode", 8f);
            return material;
        }

        // Pass 1: the selection marks the stencil buffer (nothing is drawn).
        private void WritePlacementStencil()
        {
            WriteImageStencil(placementMaskTexture);
        }

        private void WriteImageStencil(Texture mask)
        {
            if (!placementMaskWriter)
            {
                placementMaskWriter = UiMaterial("Clothing Fit placement selection writer");
                placementMaskWriter.SetFloat("_ColorMask", 0f);
                placementMaskWriter.SetFloat("_Stencil", 1f);
                placementMaskWriter.SetFloat("_StencilComp", 8f);   // Always
                placementMaskWriter.SetFloat("_StencilOp", 2f);     // Replace
                placementMaskWriter.SetFloat("_StencilWriteMask", 255f);
                placementMaskWriter.SetFloat("_StencilReadMask", 255f);
                placementMaskWriter.EnableKeyword("UNITY_UI_ALPHACLIP");
            }
            GL.Clear(true, false, Color.clear);
            placementMaskWriter.mainTexture = mask;
            GL.PushMatrix();
            try
            {
                GL.LoadOrtho();
                if (!placementMaskWriter.SetPass(0)) throw new InvalidOperationException("The selection preview could not be drawn.");
                GL.Begin(GL.QUADS);
                try
                {
                    GL.Color(Color.white);
                    GL.TexCoord2(0, 0); GL.Vertex3(0, 0, 0);
                    GL.TexCoord2(1, 0); GL.Vertex3(1, 0, 0);
                    GL.TexCoord2(1, 1); GL.Vertex3(1, 1, 0);
                    GL.TexCoord2(0, 1); GL.Vertex3(0, 1, 0);
                }
                finally { GL.End(); }
            }
            finally { GL.PopMatrix(); }
        }

        // Pass 2: the image is drawn only where the stencil was marked.
        private Material PlacementStencilMaterial(int bits)
        {
            if (!placementStencil)
            {
                placementStencil = UiMaterial("Clothing Fit placement inside selection");
                placementStencil.SetFloat("_Stencil", 1f);
                placementStencil.SetFloat("_StencilComp", 3f);      // Equal
                placementStencil.SetFloat("_StencilOp", 0f);        // Keep
                placementStencil.SetFloat("_StencilWriteMask", 0f);
                placementStencil.SetFloat("_StencilReadMask", 255f);
            }
            int mask = ((bits & 1) != 0 ? 8 : 0) | ((bits & 2) != 0 ? 4 : 0) | ((bits & 4) != 0 ? 2 : 0) | ((bits & 8) != 0 ? 1 : 0);
            placementStencil.SetFloat("_ColorMask", mask);
            return placementStencil;
        }

        // Other meshes that show the same texture (Show other materials) display
        // the placement preview too; this puts their own image back.
        private Texture PlacementReferenceSource(TexturePaintDocument doc, Texture image)
        {
            if (Projecting && placement.Document != doc) return ProjectionReferenceSource(doc, image); // By Claude (0.50.169)
            return PlacementOnModel && placement.Document == doc ? placementRt : image;
        }

        private void RestorePlacementReferences()
        {
            if (!placementRt) return;
            foreach (var entry in referenceSlots.Values)
            {
                if (!entry.Display) continue;
                foreach (var property in entry.Properties)
                    if (entry.Display.HasProperty(property.Key) && entry.Display.GetTexture(property.Key) == placementRt)
                        BindDisplayTexture(entry.Display, property.Key, property.Value.Display);
            }
        }
    }
}
