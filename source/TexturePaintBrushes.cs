using System;
using System.IO;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private Texture2D settingsBrushPreview;
        private TextureBrushShape settingsPreviewShape;
        private float settingsPreviewSoftness = -1f, settingsPreviewAspect;
        private BrushFalloff settingsPreviewFalloff, cachedFalloff; // By Claude (0.50.277)
        private bool settingsPreviewOriginalColors, settingsPreviewFlipped;
        // Mirrors every brush left-to-right in its own frame, before rotation.
        // It is a toggle that stays on across brush changes; double-Q clears it.
        private bool brushFlipped;
        private const float brushSaturation = 1f; private float settingsPreviewSaturation, cachedSaturation;

        private static void SaturateBrushColor(ref byte r, ref byte g, ref byte b, float saturation)
        {
            if (saturation == 1f) return;
            float gray = .299f * r + .587f * g + .114f * b;
            r = (byte)Mathf.Clamp(Mathf.RoundToInt(gray + (r-gray)*saturation), 0, 255);
            g = (byte)Mathf.Clamp(Mathf.RoundToInt(gray + (g-gray)*saturation), 0, 255);
            b = (byte)Mathf.Clamp(Mathf.RoundToInt(gray + (b-gray)*saturation), 0, 255);
        }
        private void DrawSettingsBrushPreview(Rect area, TextureBrushShape shape, string caption, UiTheme theme)
        {
            if (Event.current.type != EventType.Repaint) return;
            float previewAspect = StretchDrawing ? 1f : brushAspect;
            bool original = tool == 0 && mode != ClothingMaskMode && (ChannelBits & 7) != 0 &&
                (mode != 1 || unlockAlphaColors) && shape != null && shape.HasColors;
            if (!settingsBrushPreview || settingsPreviewShape != shape || settingsPreviewSoftness != softness || !ReferenceEquals(settingsPreviewFalloff, BrushFalloff.Edited) || settingsPreviewAspect != previewAspect || settingsPreviewOriginalColors != original || settingsPreviewFlipped != brushFlipped || (original && settingsPreviewSaturation != brushSaturation))
            {
                if (!settingsBrushPreview)
                {
                    settingsBrushPreview = new Texture2D(128,128,TextureFormat.RGBA32,false,PaintGameTarget.LinearUiTextures);
                    settingsBrushPreview.hideFlags = HideFlags.HideAndDontSave;
                    settingsBrushPreview.wrapMode = TextureWrapMode.Clamp;
                }
                var pixels = new Color32[128*128];
                var filter = shape == null ? default(TextureBrushShape.Filter) : shape.PrepareFilter(Mathf.Max(shape.Width,shape.Height)/128f*Mathf.Max(previewAspect,1f/previewAspect));
                for (int y=0; y<128; y++) for (int x=0; x<128; x++)
                {
                    float u=((x+.5f)/64-1)/Mathf.Min(1f,previewAspect), v=((y+.5f)/64-1)/Mathf.Min(1f,1f/previewAspect);
                    if (brushFlipped) u=-u;
                    float distance=Mathf.Sqrt(u*u+v*v);
                    byte r=255, g=255, b=255;
                    float coverage = original ? filter.SampleColor(u,v,out r,out g,out b) : shape != null ? filter.Sample(u,v) :
                        RoundBrushWeight(distance, softness, BrushFalloff.Edited);
                    if (original) SaturateBrushColor(ref r,ref g,ref b,brushSaturation);
                    pixels[y*128+x]=new Color32(r,g,b,(byte)Mathf.RoundToInt(255*coverage));
                }
                settingsBrushPreview.SetPixels32(pixels); settingsBrushPreview.Apply(false,false);
                settingsPreviewShape=shape; settingsPreviewSoftness=softness; settingsPreviewFalloff=BrushFalloff.Edited; settingsPreviewAspect=previewAspect; settingsPreviewOriginalColors=original; settingsPreviewSaturation=brushSaturation; settingsPreviewFlipped=brushFlipped;
            }
            GUI.BeginGroup(area);
            Matrix4x4 previous=GUI.matrix; Color previousColor=GUI.color;
            try
            {
                GUI.color=new Color(.1f,.13f,.18f,1);
                GUI.DrawTexture(new Rect(area.width*.5f-58,2,116,116),Texture2D.whiteTexture);
                PreviewGuiGeometry.Rotate(-brushRotation,new Vector2(area.width*.5f,60));
                GUI.color=new Color(1f,1f,1f,opacity);
                GUI.DrawTexture(new Rect(area.width*.5f-40,20,80,80),settingsBrushPreview);
            }
            finally { GUI.matrix=previous;GUI.color=previousColor;GUI.EndGroup(); }
            if (!string.IsNullOrEmpty(caption))
            {
                var name=new GUIContent(caption);
                float width=Mathf.Min(area.width,theme.TargetLabel.CalcSize(name).x+8);
                ScaledWindowControls.Label(new Rect(area.center.x-width*.5f,area.yMax-22,width,22),name,theme.TargetLabel);
            }
        }
        private TextureBrushShape brushShape;
        private Texture2D brushShapePreview, brushColorPreview;
        private string brushShapeName="Round";
        private string[] brushFiles=new string[0];
        private bool brushList, brushFilesKnown;
        private string activeBrushFile, hoverBrushFile, hoverBrushError;
        private TextureBrushShape hoverBrush;
        private float readHoverAt;
        private float brushAspect = 1f;
        private TextureBrushShape aspectShape, aspectSource;
        private float cachedAspect, cachedSoftness;
        private bool cachedFlip;
        private TextureBrushShape StrokeShape(bool groupStroke=false, bool originalAspect=false)
        {
            float aspect = originalAspect ? 1f : brushAspect;
            bool naturalAspect = Mathf.Abs(aspect - 1f) < .001f;
            // A circle is unchanged by flipping. Keep it on the distance-based
            // round path even when Flip remains selected from an image brush.
            if (brushShape == null && naturalAspect) return null;
            float saturation = (groupStroke ? GroupBrushHasColors : UsesOriginalBrushColors) ? brushSaturation : 1f;
            if (naturalAspect && saturation == 1f && !brushFlipped) return brushShape;
            if (aspectShape != null && aspectSource == brushShape && cachedAspect == aspect && cachedSoftness == softness && ReferenceEquals(cachedFalloff, BrushFalloff.Active) && cachedSaturation == saturation && cachedFlip == brushFlipped) return aspectShape;
            // By Claude (0.43.74): the stroke copy is square (the footprint), so proportions stay.
            int width = brushShape == null ? 256 : brushShape.Side;
            int height = width;
            byte[] rgba = new byte[width * height * 4];
            float xScale = Mathf.Min(1f, aspect), yScale = Mathf.Min(1f, 1f / aspect);
            bool original = brushShape != null && brushShape.HasColors;
            var filter = brushShape == null ? default(TextureBrushShape.Filter) : brushShape.PrepareFilter(Mathf.Max(1f / xScale, 1f / yScale));
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    float u = ((x + .5f) / width * 2 - 1) / xScale;
                    float v = ((y + .5f) / height * 2 - 1) / yScale;
                    if (brushFlipped) u = -u;
                    int sourceX = brushFlipped ? width - 1 - x : x;
                    float coverage;
                    byte r=0, g=0, b=0;
                    if (original)
                    {
                        if (naturalAspect && brushShape.Width == brushShape.Height)
                        {
                            int offset = (y * width + sourceX) * 4;
                            r = brushShape.ColorRgba[offset]; g = brushShape.ColorRgba[offset+1]; b = brushShape.ColorRgba[offset+2];
                            coverage = brushShape.ColorRgba[offset+3] / 255f;
                        }
                        else coverage = filter.SampleColor(u,v,out r,out g,out b);
                        SaturateBrushColor(ref r,ref g,ref b,saturation);
                    }
                    else if (brushShape != null) coverage = filter.Sample(u,v);
                    else
                    {
                        float distance = Mathf.Sqrt(u * u + v * v);
                        coverage = RoundBrushWeight(distance, softness, BrushFalloff.Active);
                    }
                    int at = (y * width + x) * 4;
                    rgba[at] = r; rgba[at+1] = g; rgba[at+2] = b;
                    rgba[at+3] = (byte)Mathf.RoundToInt(255*coverage);
                }
            aspectShape = new TextureBrushShape(width, height, rgba, original);
            if (brushShape != null) { aspectShape.IsRelief = brushShape.IsRelief; aspectShape.SignedRelief = brushShape.SignedRelief; aspectShape.ReliefDepth = brushShape.ReliefDepth; } // By Claude (0.43.69)
            aspectSource = brushShape; cachedAspect = aspect; cachedSoftness = softness; cachedFalloff = BrushFalloff.Active; cachedSaturation = saturation; cachedFlip = brushFlipped;
            return aspectShape;
        }
        private float brushRotation,brushSpacing=.25f,imageSpacing=1.6f;
        // Picker order is Round, the most recent session brush (if any), then files.
        // By Claude (0.50.22): Round, the built-in shapes, the session brush (if any), then files.
        private static int BuiltInShapeCount { get { return BuiltInShapes.Names.Length; } }
        private int MotifChoice { get { return 1+BuiltInShapeCount; } }
        private int FileChoiceStart { get { return 1+BuiltInShapeCount+(sessionMotif==null?0:1); } }
        private static bool IsBuiltInShapeChoice(int choice) { return choice>=1 && choice<=BuiltInShapeCount; }
        private readonly TextureBrushShape[] builtInShapes=new TextureBrushShape[BuiltInShapes.Names.Length];
        private readonly TextureBrushShape[] artworkPreviews = new TextureBrushShape[BuiltInShapes.Artwork.Length];
        private TextureBrushShape BuiltInShape(int index, bool preview = false)
        {
            if (builtInShapes[index] != null) return builtInShapes[index];
            int artwork = index - BuiltInShapes.ProceduralCount;
            if (artwork >= 0)
            {
                if (preview && artworkPreviews[artwork] != null) return artworkPreviews[artwork];
                var shape = DecodeBrushShape(BundledArtwork.ReadPng(BuiltInShapes.Artwork[artwork]), preview, false);
                if (preview) return artworkPreviews[artwork] = shape;
                builtInShapes[index] = shape;
            }
            else builtInShapes[index] = new TextureBrushShape(BuiltInShapes.Size,BuiltInShapes.Size,BuiltInShapes.Rgba(index),false);
            return builtInShapes[index];
        }
        private bool IsBuiltInShape(TextureBrushShape shape) { return shape!=null && Array.IndexOf(builtInShapes,shape)>=0; }

        private int CurrentBrushChoice()
        {
            if(brushShape==null)return 0;
            int builtIn=Array.IndexOf(builtInShapes,brushShape);
            if(builtIn>=0)return 1+builtIn;
            if(brushShape==sessionMotif)return MotifChoice;
            int index=Array.IndexOf(brushFiles,activeBrushFile);
            return index<0?-1:FileChoiceStart+index;
        }

        private int AdjacentBrushChoice(int current, int direction)
        {
            int count=FileChoiceStart+brushFiles.Length;
            return current<0?(direction>0?0:count-1):(current+count+direction)%count;
        }

        private int skippedBrushChoice=-1;
        private int queuedBrushSteps;

        private void ApplyQueuedBrushSteps()
        {
            // Crossing Round changes the number of IMGUI controls. Switch between
            // GUI event passes so the old layout is never used to draw the new one.
            int steps=queuedBrushSteps;
            queuedBrushSteps=0;
            int direction=Math.Sign(steps);
            for(int i=0;i<Math.Abs(steps);i++)
            {
                try { CycleBrush(direction); }
                catch(Exception ex) { Message("Could not select brush: "+ex.Message); }
            }
        }


        private void CycleBrush(int direction)
        {
            if(!brushFilesKnown)RefreshBrushFiles();
            int from=skippedBrushChoice<0?CurrentBrushChoice():skippedBrushChoice;
            int next=AdjacentBrushChoice(from,direction);
            // A broken PNG reports its error once per step without trapping the wheel on that file.
            skippedBrushChoice=next;
            ChooseBrush(next);
            skippedBrushChoice=-1;
        }

        private void ChooseBrush(int choice)
        {
            if(choice==0) { ClearBrushShape();brushAspect=1f; }
            else if(IsBuiltInShapeChoice(choice)) { InstallBrushShape(BuiltInShape(choice-1),BuiltInShapes.Names[choice-1]);brushAspect=1f; } // By Claude (0.50.22)
            else if(choice<FileChoiceStart) { InstallBrushShape(sessionMotif,sessionMotifName);brushAspect=1f; }
            else LoadBrushShape(brushFiles[choice-FileChoiceStart]);
        }

        private bool PointerOverBrushControl(Rect rect)
        {
            // By Claude (0.43.30): the toolbar's brush panel is outside the main window's scroll area.
            if (toolbarPopupDrawing) return GUI.enabled && rect.Contains(Event.current.mousePosition);
            if (drawingFloatingTools) return GUI.enabled && rect.Contains(Event.current.mousePosition) &&
                (!floatingPickerHost.HasBounds || floatingPickerHost.Screen.Contains(GUIUtility.GUIToScreenPoint(Event.current.mousePosition)));
            return GUI.enabled && rect.Contains(Event.current.mousePosition) &&
                (!haveInspectionScrollBounds || inspectionScrollBounds.Contains(InspectionScreenPoint(Event.current.mousePosition))); // By Claude (0.50.198)
        }


        private void DrawBrushSettings(UiTheme theme, bool pathArtwork = false)
        {
            if(tool==2||tool==3)return;
            if (StretchDrawing)
            {
                brushRotation = PaintSlider("Brush rotation", brushRotation, -180, 180, "°", "Rotate the stretched brush around its center.", theme);
                if (GUILayout.Button(new GUIContent("Reset rotation", "Return the brush rotation to 0 degrees."), GUILayout.Width(125))) brushRotation = 0f;
                return;
            }
            if(toolbarFlow)
            {
                // By Claude (0.43.30): in the toolbar each slider is followed by its own reset button.
                GUILayout.Label(new GUIContent("Brush aspect ratio: " + brushAspect.ToString("0.00") + " : 1", "Stretch or flatten the round brush or loaded image. Size keeps the longest side fixed. Reset restores the original proportions."));
                float aspectPosition = PaintSliderTrack((float)Math.Log(brushAspect, 2), -3f, 3f, theme);
                brushAspect = (float)Math.Pow(2, aspectPosition);
                if (GUILayout.Button(new GUIContent("Reset proportions", "Restore the brush's original width and height proportions."), GUILayout.Width(145))) brushAspect = 1f;
                brushRotation=PaintSlider("Brush rotation",brushRotation,-180,180,"°","Rotate the current brush shape around its center. A circular round brush looks the same at every angle; changing its proportions makes the rotation visible.",theme);
                if (GUILayout.Button(new GUIContent("Reset rotation", "Return the brush rotation to 0 degrees. Its shape and proportions are kept."), GUILayout.Width(125))) brushRotation = 0f;
            }
            else
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(new GUIContent("Brush aspect ratio: " + brushAspect.ToString("0.00") + " : 1", "Stretch or flatten the round brush or loaded image. Size keeps the longest side fixed. Reset restores the original proportions."));
                if (GUILayout.Button(new GUIContent("Reset proportions", "Restore the brush's original width and height proportions."), GUILayout.Width(145))) brushAspect = 1f;
                if (GUILayout.Button(new GUIContent("Reset rotation", "Return the brush rotation to 0 degrees. Its shape and proportions are kept."), GUILayout.Width(125))) brushRotation = 0f;
                GUILayout.EndHorizontal();
                float aspectPosition = PaintSliderTrack((float)Math.Log(brushAspect, 2), -3f, 3f, theme);
                brushAspect = (float)Math.Pow(2, aspectPosition);
                brushRotation=PaintSlider("Brush rotation",brushRotation,-180,180,"°","Rotate the current brush shape around its center. A circular round brush looks the same at every angle; changing its proportions makes the rotation visible.",theme);
            }
            if (Spraying || (DrawingMode && brushShape == null)) return;
            if (pathArtwork)
                pathRepeatSpacing = PaintSlider("Repeat spacing", pathRepeatSpacing * 100, 25, 500, "% of stamp size",
                    "Distance between stamp centers along the fabric. At 100% they are one stamp size apart.", theme) / 100;
            else if(brushShape!=null)
            {
                imageSpacing=PaintSlider("Image spacing",imageSpacing*100,150,500,"% of image width",DrawingMode ? "Distance between brush impressions along the stroke or outline." : "Distance between separate image impressions while dragging. Click once for one image. Holding still adds no paint.",theme)/100;
                if (!DrawingMode) GUILayout.Label(new GUIContent("Click once for one impression. Drag to repeat with gaps; holding still adds no paint.","Image spacing measures how far you move before another impression is placed. The minimum keeps separate images from becoming a continuous brush stroke."),theme.MeshDetail);
            }
            else
            {
                brushSpacing=PaintSlider("Brush spacing",brushSpacing*100,5,150,"% of brush radius","Distance between the small round marks that make up a stroke. Smaller spacing makes a more continuous line and requires more painting work.",theme)/100;
                // By Claude (0.43.34)
                if(toolChips)return; // By Claude (0.43.84): a chip in the Paint tools card
                bool smoothEdges=GUILayout.Toggle(PaintEdgePreferences.Smooth,new GUIContent("Smooth brush edges","Blend the edge of the round brush across about one texture pixel, the way drawing programs do. Small and hard brushes then paint clean, soft lines instead of jagged pixel steps. Turn off for a pixel-sharp edge. Works the same in 3D, in the 2D view and when painting several meshes."));
                if(smoothEdges!=PaintEdgePreferences.Smooth)PaintEdgePreferences.Smooth=smoothEdges;
            }
        }
        private void DrawBrushBoundary(Vector2 center, float size, Color color, float thickness)
        {
            if (tool == 2 || Mathf.Abs(brushAspect - 1f) < .001f) { Circle(center, size, color, thickness); return; }
            float angle = -brushRotation * Mathf.Deg2Rad;
            Vector2 right = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * (size * Mathf.Min(1f, brushAspect));
            Vector2 up = new Vector2(-Mathf.Sin(angle), Mathf.Cos(angle)) * (size * Mathf.Min(1f, 1f / brushAspect));
            Vector2 previous = center + right;
            for (int i = 1; i <= 48; i++)
            {
                float a = i * Mathf.PI * 2 / 48;
                Vector2 next = center + right * Mathf.Cos(a) + up * Mathf.Sin(a);
                Line(previous, next, color, thickness); previous = next;
            }
        }
        private void RefreshBrushFiles()
        {
            string folder=PluginOutputPaths.PaintingBrushes;
            brushFiles=Directory.Exists(folder)?Directory.GetFiles(folder,"*.png"):new string[0];Array.Sort(brushFiles,StringComparer.OrdinalIgnoreCase);
            brushFilesKnown=true;skippedBrushChoice=-1;hoverBrushFile=null;hoverBrush=null;hoverBrushError=null;DisposeBrushThumbnails();
        }
        private void ClearBrushShape()
        {
            dragPaintMode = false;
            if(settingsBrushPreview)UnityEngine.Object.Destroy(settingsBrushPreview);settingsBrushPreview=null;settingsPreviewShape=null;settingsPreviewSoftness=-1f;
            skippedBrushChoice=-1;activeBrushFile=null;hoverBrush=null;hoverBrushFile=null;hoverBrushError=null;
            brushShape=null;brushShapeName="Round";brushRotation=0;aspectShape=null;aspectSource=null;
            if(brushShapePreview)UnityEngine.Object.Destroy(brushShapePreview);brushShapePreview=null;
            if(brushColorPreview)UnityEngine.Object.Destroy(brushColorPreview);brushColorPreview=null;
        }
        private void LoadBrushShape(string path)
        {
            InstallBrushShape(ReadBrushShape(path,false),BrushFileLabel(path));
            activeBrushFile=path;
        }

        private static TextureBrushShape ReadBrushShape(string path,bool thumbnail,bool? keepColors=null)
        {
            var file=new FileInfo(path);if(file.Length>17*1024*1024)throw new InvalidOperationException("Choose a brush PNG smaller than 17 MB.");
            if (!keepColors.HasValue && IsColorBrushFile(path)) keepColors = true;
            var shape = DecodeBrushShape(File.ReadAllBytes(path), thumbnail, keepColors);
            ReadReliefBrushMarks(path, shape);
            return shape;
        }

        private static TextureBrushShape DecodeBrushShape(byte[] png, bool thumbnail, bool? keepColors)
        {
            TextureBrushShape.ValidatePng(png);
            Texture2D loaded=new Texture2D(2,2,TextureFormat.RGBA32,thumbnail,true);
            try
            {
                loaded.hideFlags=HideFlags.HideAndDontSave;
                if(!loaded.LoadImage(png))throw new InvalidOperationException("This brush image could not be read. Choose a PNG image.");
                // Use a small mip for hover, preserving the full-resolution file for painting.
                int mip=0,width=loaded.width,height=loaded.height;
                while(thumbnail && mip+1<loaded.mipmapCount && Math.Max(width,height)>256)
                { mip++;width=Math.Max(1,width/2);height=Math.Max(1,height/2); }
                Color32[] raw=loaded.GetPixels32(mip);var bytes=new byte[raw.Length*4];for(int i=0;i<raw.Length;i++){bytes[i*4]=raw[i].r;bytes[i*4+1]=raw[i].g;bytes[i*4+2]=raw[i].b;bytes[i*4+3]=raw[i].a;}
                return new TextureBrushShape(width,height,bytes,keepColors ?? BrushImageHasColors(bytes));
            }
            finally{UnityEngine.Object.Destroy(loaded);}
        }
        private void InstallBrushShape(TextureBrushShape shape, string name)
        {
            Texture2D preview=null, colorPreview=null;
            try
            {
                preview=BuildBrushCursorTexture(shape,false,brushFlipped);
                if(shape.HasColors)colorPreview=BuildBrushCursorTexture(shape,true,brushFlipped);
                ClearBrushShape();
                brushShape=shape; brushShapePreview=preview; brushColorPreview=colorPreview; brushShapeName=name;
                preview=null; colorPreview=null;
            }
            finally
            {
                if(preview)UnityEngine.Object.Destroy(preview);
                if(colorPreview)UnityEngine.Object.Destroy(colorPreview);
            }
        }
        private void SetBrushFlipped(bool value)
        {
            if (brushFlipped == value) return;
            Texture2D preview = null, colorPreview = null;
            if (brushShape != null)
            {
                try
                {
                    preview = BuildBrushCursorTexture(brushShape,false,value);
                    if (brushShape.HasColors) colorPreview = BuildBrushCursorTexture(brushShape,true,value,brushSaturation);
                }
                catch { if (preview) UnityEngine.Object.Destroy(preview); throw; }
                if (brushShapePreview) UnityEngine.Object.Destroy(brushShapePreview);
                if (brushColorPreview) UnityEngine.Object.Destroy(brushColorPreview);
                brushShapePreview = preview; brushColorPreview = colorPreview;
            }
            brushFlipped = value;
        }
        private static Texture2D BuildBrushCursorTexture(TextureBrushShape shape,bool original,bool flipped,float saturation=1f)
        {
            var pixels=new Color32[128*128];
            var filter=shape.PrepareFilter(Mathf.Max(shape.Width,shape.Height)/128f);
            for(int y=0;y<128;y++)for(int x=0;x<128;x++)
            {
                byte r=255,g=255,b=255;
                float u=(x+.5f)/64-1,v=(y+.5f)/64-1;
                if(flipped)u=-u;
                float coverage=original?filter.SampleColor(u,v,out r,out g,out b):filter.Sample(u,v);
                if (original) SaturateBrushColor(ref r,ref g,ref b,saturation);
                pixels[y*128+x]=new Color32(r,g,b,(byte)Mathf.RoundToInt(180*coverage));
            }
            var preview=new Texture2D(128,128,TextureFormat.RGBA32,false,PaintGameTarget.LinearUiTextures);
            try
            {
                preview.hideFlags=HideFlags.HideAndDontSave;preview.wrapMode=TextureWrapMode.Clamp;
                preview.SetPixels32(pixels);preview.Apply(false,true);
                return preview;
            }
            catch {UnityEngine.Object.Destroy(preview);throw;}
        }
        private void DrawShapePreview(Vector2 position,Color tint,bool mirrored)
        {
            if(!brushShapePreview)return;Camera camera=Camera.main;if(!camera)return;
            TexturePaintSurface.Hit hit=mirrored?mirroredHover:hover;float world=WorldRadius(camera,hit.Point);
            Quaternion turn=Quaternion.AngleAxis(brushRotation,camera.transform.forward);
            Vector3 right=turn*camera.transform.right,up=turn*camera.transform.up;
            if(mirrored){right=TexturePaintSurface.ReflectDirection(right,MirrorNormal);up=TexturePaintSurface.ReflectDirection(up,MirrorNormal);}
            Vector3 center=camera.WorldToScreenPoint(hit.Point),r=camera.WorldToScreenPoint(hit.Point+right*world)-center,u=camera.WorldToScreenPoint(hit.Point+up*world)-center;
            r *= Mathf.Min(1f, brushAspect); u *= Mathf.Min(1f, 1f / brushAspect);
            float reach=Mathf.Max(new Vector2(r.x,r.y).magnitude,new Vector2(u.x,u.y).magnitude)*1.5f;
            var cursorBounds=new Rect(position.x-reach,position.y-reach,reach*2,reach*2);
            if(inputWindow.Overlaps(cursorBounds) || (checklistBounds.width>0 && checklistBounds.Overlaps(cursorBounds)) || ToolbarOverlaps(cursorBounds))return;
            Matrix4x4 old=GUI.matrix;Color oldColor=GUI.color;
            try
            {
                Matrix4x4 transform=Matrix4x4.identity;
                transform.m00=r.x;transform.m10=-r.y;transform.m01=-u.x;transform.m11=u.y;transform.m03=position.x;transform.m13=position.y;
                bool original=brushColorPreview && (PaintAcrossCheckedMeshes ? GroupBrushHasColors : UsesOriginalBrushColors);
                GUI.matrix=old*transform;GUI.color=original?new Color(1f,1f,1f,.8f):new Color(tint.r,tint.g,tint.b,.8f);
                GUI.DrawTexture(new Rect(-1,-1,2,2),original?brushColorPreview:brushShapePreview);
            }
            finally{GUI.matrix=old;GUI.color=oldColor;}
        }
    }
}
