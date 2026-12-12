using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private const int NoiseEffect = -2;
        private enum NoiseArea { Uvs, Selection, Paint }

        private static readonly GUIContent[] NoiseAreaOptions = {
            new GUIContent("Inside mesh UVs", "Fill the parts of the texture used by the mesh. Leave unused space clear."),
            new GUIContent("Current selection", "Add grain only to the pixels, faces or UV islands you selected."),
            new GUIContent("Painted area of active layer", "Add grain only where the active layer has paint. Faint paint gets less grain.")
        };
        private static readonly GUIContent[] NoiseScopeOptions = {
            new GUIContent("Checked meshes", "Use this type of texture on every checked mesh that supports it."),
            new GUIContent("Shown in 2D", "Use only the material shown in the 2D view.")
        };
        private static readonly GUIContent[] NoiseColorChannels = {
            new GUIContent("Color", "Add grain to the surface color and keep its transparency."),
            new GUIContent("Transparency", "Make spots more or less see-through and keep their color.")
        };
        private static readonly GUIContent[] NoiseMaskChannels = {
            new GUIContent("RGB", "Add grain to red, green and blue together."),
            new GUIContent("Red", "Change just the red channel of this texture."),
            new GUIContent("Green", "Change just the green channel of this texture."),
            new GUIContent("Blue", "Change just the blue channel of this texture."),
            new GUIContent("Alpha", "Change just the alpha channel of this texture.")
        };
        private static readonly GUIContent[] NoiseSwatches = {
            new GUIContent("Black", "Add grain using the black value of the clothing color mask."),
            new GUIContent("Red", "Add grain using the red value of the clothing color mask."),
            new GUIContent("Green", "Add grain using the green value of the clothing color mask."),
            new GUIContent("Blue", "Add grain using the blue value of the clothing color mask.")
        };
        private static readonly GUIContent[] NoiseGrainStyles = {
            new GUIContent("Light and dark grain", "Lighten and darken spots across the texture."),
            new GUIContent("Colored grain", "Add flecks of a color you choose. Use Grain color to pick the shade.")
        };

        private sealed class NoiseSource
        {
            internal Renderer Piece;
            internal Material Material;
            internal TexturePaintDocument Doc;
            internal int Slot, Mode, Overlay, Width, Height;
            internal NoiseArea Area;
            internal byte[] Mask;
            internal string Label;
            // Null means only the material shown in 2D. A group keeps each captured
            // selection so Update preview can change the grain without changing the area.
            internal List<NoiseSource> Members;
            internal int Unavailable, EmptyAreas;
            internal long Bytes { get { return Mask == null ? 0 : Mask.LongLength; } }
        }

        private NoiseArea noiseArea;
        private NoiseSource noiseSource;
        private int noiseSeed = 173205, noiseChannel, noiseSwatch = 1;
        private bool noiseTransparency, noiseViewedOnly, noiseUseColor;
        private const string NoiseColorId = "texture-paint-noise-grain";
        private Color noiseColor = Color.white;
        private int noiseSettingsMode = -1;
        // By Claude (0.50.245): Pattern Grain / Cells and the cell settings.
        private int noisePattern, noiseCellDraw;
        private float noiseCellSize = 32, noiseCellLine = 3, noiseIrregular = .8f;
        private static readonly GUIContent[] NoisePatternOptions = {
            new GUIContent("Grain", "Soft random speckles and patches."),
            new GUIContent("Cells", "Random cells with lines where they meet: cracked paint, crackle, giraffe print, dry mud, mosaic tiles.") };
        private static readonly GUIContent[] NoiseCellDrawOptions = {
            new GUIContent("Lines", "Only the lines between the cells."),
            new GUIContent("Filled cells", "Each cell gets a slightly different shade; no lines."),
            new GUIContent("Both", "Shaded cells with lines between them.") };
        private float noiseSize = 3, noiseStrength = .22f, noiseStretch = 1, noiseAngle;
        private Action noiseRequest;
        private long noiseScratch;
        private bool NoisePreview { get { return bakePreview != null && bakePreview.Effect == NoiseEffect; } }
        private long NoiseWorkspaceBytes
        {
            get
            {
                if (noiseSource == null) return noiseScratch;
                long bytes = noiseScratch + noiseSource.Bytes;
                if (noiseSource.Members != null) foreach (var member in noiseSource.Members) bytes += member.Bytes;
                return bytes;
            }
        }

        private bool ViewingNoiseSource(NoiseSource source)
        {
            return source != null && source.Doc == document && source.Mode == mode &&
                source.Piece == target && source.Slot == slot && (mode != OverlayMode || source.Overlay == overlayType);
        }

        private static bool NoiseChannelChoice(int paintMode)
        {
            return HasPaintChannelChoice(paintMode) || paintMode == HairGlossMode;
        }

        private bool CanChooseGrainColor(int paintMode)
        {
            return (paintMode == 0 && !noiseTransparency) || paintMode == OverlayMode ||
                (NoiseChannelChoice(paintMode) && noiseChannel == 0);
        }

        private void DrawNoiseBake(UiTheme theme)
        {
            if (document == null || !target) { GUILayout.Label("Choose a texture on the model first.", theme.MeshDetail); return; }
            if (noiseSettingsMode != mode)
            {
                noiseSettingsMode = mode;
                noiseChannel = PaintChannel;
                noiseTransparency = mode == 0 && mainTransparency;
            }
            bool before = GUI.enabled, preview = NoisePreview;
            bool available = before && !Busy && !gesture && !finishStroke && !uniformHeld && !Placing && !HasPendingConfirmation && bakeJob == null;
            bool owns = !preview || ViewingNoiseSource(noiseSource);
            GUI.enabled = available && !preview;
            GUILayout.Label("Apply noise to", theme.MeshDetail);
            noiseArea = (NoiseArea)GUILayout.Toolbar((int)noiseArea, NoiseAreaOptions, theme.BakeSetting); // By Claude (0.50.94): Bake effects setting style
            if (preview && noiseSource != null) GUILayout.Label("Preview on " + noiseSource.Label, theme.MeshDetail);

            if (MultiMeshPainting)
            {
                bool grouped = preview ? noiseSource != null && noiseSource.Members != null : CanGroupNoise();
                GUI.enabled = available && !preview && grouped;
                int scope = GUILayout.Toolbar(grouped && !noiseViewedOnly ? 0 : 1, NoiseScopeOptions, theme.BakeSetting);
                if (GUI.enabled) noiseViewedOnly = scope == 1;
                if (!MultiModeSupported(mode))
                    GUILayout.Label("Skin overlays use the material shown in 2D.",theme.MeshDetail);
            }
            GUI.enabled = available && owns;
            if (mode == 0)
                noiseTransparency = GUILayout.Toolbar(noiseTransparency ? 1 : 0, NoiseColorChannels, theme.BakeSetting) == 1;
            else if (NoiseChannelChoice(mode))
            {
                if (mode >= FirstCustomTextureMode) noiseChannel = document.CustomNoiseChannel < 0 ? PaintChannel : document.CustomNoiseChannel;
                noiseChannel = GUILayout.Toolbar(noiseChannel, NoiseMaskChannels, theme.BakeSetting);
                if (mode >= FirstCustomTextureMode) document.CustomNoiseChannel = noiseChannel;
            }
            else if (mode == ClothingMaskMode)
            {
                GUILayout.Label("Mask value",theme.MeshDetail);
                noiseSwatch=GUILayout.Toolbar(noiseSwatch,NoiseSwatches,theme.BakeSetting);
            }
            if (CanChooseGrainColor(mode))
            {
                noiseUseColor = GUILayout.Toolbar(noiseUseColor ? 1 : 0, NoiseGrainStyles, theme.BakeSetting) == 1;
                if (noiseUseColor)
                    noiseColor = picker.Draw(NoiseColorId, "Grain color", noiseColor, theme, "Display color", false,
                        "Choose the color of the grain. You can use the wheel or enter RGB or hex values.");
            }
            noisePattern = GUILayout.Toolbar(Mathf.Clamp(noisePattern, 0, 1), NoisePatternOptions, theme.BakeSetting); // By Claude (0.50.245)
            if (noisePattern == 1)
            {
                noiseCellDraw = GUILayout.Toolbar(Mathf.Clamp(noiseCellDraw, 0, 2), NoiseCellDrawOptions, theme.BakeSetting);
                noiseCellSize=PaintSlider("Cell size",noiseCellSize,4,256," px","How wide a cell is, in texture pixels.",theme,false);
                if (noiseCellDraw != 1) noiseCellLine=PaintSlider("Line width",noiseCellLine,.5f,32," px","How thick the lines between cells are, in texture pixels.",theme,false);
                noiseIrregular=PaintSlider("Irregularity",noiseIrregular*100,0,100,"%","0% gives an even honeycomb; higher values give uneven, cracked-looking cells.",theme,false)/100;
            }
            else noiseSize=PaintSlider("Grain size",noiseSize,1,64," px","Smaller values give fine speckles. Larger values give broader patches.",theme,false);
            noiseStrength=PaintSlider("Strength",noiseStrength*100,0,100,"%","Increase this to make the grain more noticeable.",theme,false)/100;
            noiseStretch=PaintSlider("Stretch",noiseStretch*100,100,800,"%","Stretch round speckles into longer streaks.",theme,false)/100;
            noiseAngle=PaintSlider("Angle",noiseAngle,-180,180,"°","Turn the grain to change the direction of the streaks.",theme,false);
            if (GUILayout.Button(new GUIContent("New pattern","Scatter the grain in a new arrangement using the same settings."),theme.BakeSettingAction)) // By Claude (0.50.94): Bake effects setting style
                unchecked { noiseSeed = noiseSeed * 1664525 + 1013904223; }

            bool sourceReady = preview || (UseCheckedNoise() ? multiTargets.Exists(item => item.Visible && NoiseAreaAvailable(item.Document,item.Surface)) :
                noiseArea == NoiseArea.Uvs ? HasSelectionTransferUvsSafe() :
                noiseArea == NoiseArea.Selection ? HasViewedEffectSelection() :
                document.Active.Visible && document.Active.Opacity > 0 && document.Active.Tiles.Count > 0);
            if (!sourceReady) GUILayout.Label(noiseArea == NoiseArea.Selection ? "Select an area on the source texture." :
                noiseArea == NoiseArea.Paint ? "Choose a visible layer with painted pixels." : "This mesh has no usable UVs for this texture.",theme.MeshDetail);
            if (!owns) GUILayout.Label("Return to the previewed texture to update its grain, or keep or discard this preview first.",theme.MeshDetail);
            GUI.enabled = available && owns && sourceReady && noiseStrength > 0 &&
                (preview ? BakePreviewReplaceable() : bakePreview == null);
            if (GUILayout.Button(new GUIContent(preview ? "Update preview" : "Preview noise",preview ? "Replace this preview with the grain made from your current settings." : "Show the grain on the open texture. You can keep it as a layer or discard it."),theme.PendingWrappedButton))
            {
                var doc=document; var layer=doc.Active; var piece=target; int materialSlot=slot;
                noiseRequest=delegate {
                    if (doc!=document || doc.Active!=layer || piece!=target || materialSlot!=slot) throw new InvalidOperationException("The active texture or layer changed. Preview again.");
                    StartNoiseBake(preview);
                };
            }
            if (preview)
            {
                GUILayout.BeginHorizontal();
                GUI.enabled = available;
                if (GUILayout.Button(new GUIContent("Keep as layer","Keep this grain as an editable layer. You can undo it later."),theme.PendingWrappedButton))
                { KeepBakePreview(); ResetNoiseBake(); }
                if (GUILayout.Button(new GUIContent("Discard","Remove the grain from this preview and keep the other layers."),theme.DangerWrappedButton))
                    noiseRequest=delegate { DiscardBakePreview(); ResetNoiseBake(); };
                GUILayout.EndHorizontal();
                if (!enabled || !previewEnabled) GUILayout.Label("Enable editing and Preview while editing to see the result on the model.",theme.MeshDetail);
            }
            else if (bakePreview != null) GUILayout.Label("Keep or discard the other bake preview first.",theme.MeshDetail);
            GUI.enabled=before;
        }

        private bool HasSelectionTransferUvsSafe() { return surface != null && surface.Positions != null && HasSelectionTransferUvs(surface); }

        private void ResetNoiseBake()
        {
            if (picker != null && picker.OpenId == NoiseColorId) picker.Close();
            noiseRequest=null; noiseSource=null; noiseScratch=0; noiseSettingsMode=-1;
        }

        private void TickNoiseBake()
        {
            if (picker != null && picker.OpenId == NoiseColorId &&
                (!active || !InProjectWork || !bakeOpen || bakeEffect != BakeNoiseTile || document == null ||
                 !noiseUseColor || !CanChooseGrainColor(mode))) picker.Close();
            if (!Busy) { noiseScratch=0; if (!NoisePreview) noiseSource=null; }
            var next=noiseRequest; noiseRequest=null;
            if (next!=null && active && InProjectWork && !Busy && !uniformHeld && !HasPendingConfirmation)
                try { next(); } catch(Exception ex) { ReportBakeStatus(BakeNoiseTile,"Noise: "+ex.Message); }
        }
    }
}
