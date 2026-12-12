using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class BorderEditor
    {
        // These buttons have their own meanings in the pattern editor. In particular,
        // Draw, Fill and Select affect the repeat, never the main painting layer.
        private static readonly GUIContent[] Tabs = {
            new GUIContent("Draw", "Paint, erase, stamp a brush or move part of your pattern."),
            new GUIContent("Warp", "Drag over existing artwork to reshape it."),
            new GUIContent("Text", "Type lettering, choose a font and place the text on your pattern.")
        };
        private static readonly GUIContent[] Tools = {
            new GUIContent("Pen", "Draw freely. Lift the pen and paint again to build up the color."),
            new GUIContent("Eraser", "Brush over the pattern to make it transparent. Lower Strength to erase gently."),
            new GUIContent("Line", "Drag from one end of the line to the other. Size controls its thickness."),
            new GUIContent("Curve", "Drag between two points, then drag the pink square to bend the line."),
            new GUIContent("Rectangle", "Drag between opposite corners. Turn on Filled to paint the inside too."),
            new GUIContent("Ellipse", "Drag to draw an oval. Turn on Filled to paint the inside too."),
            new GUIContent("Brush shape", "Click to stamp the shape at the size shown. Drag to stretch it wider or taller."),
            new GUIContent("Fill", "Click to fill the connected area of the same color. You can also fill an empty area."),
            new GUIContent("Select", "Drag a box around part of the pattern. Drag inside the box to move it, or use the controls to copy or turn it.")
        };
        private static readonly GUIContent[] WarpNames = {
            new GUIContent("Push", "Drag to pull the artwork along with the brush."),
            new GUIContent("Expand", "Push the artwork out from the centre of the brush to make details larger."),
            new GUIContent("Shrink", "Pull the artwork toward the centre of the brush to make details smaller."),
            new GUIContent("Swirl", "Twist the artwork around the centre of the brush."),
            new GUIContent("Smooth", "Gently blend nearby colors to soften rough edges.")
        };
        private static readonly GUIContent[] Tips = {
            new GUIContent("Blossom", "Stamp a flower in the chosen color."),
            new GUIContent("Heart", "Stamp a heart in the chosen color."),
            new GUIContent("Diamond", "Stamp a diamond in the chosen color."),
            new GUIContent("Current brush", "Stamp the brush you picked. Brushes with their own colors keep those colors.")
        };
        private static readonly GUIContent[] Placements = {
            new GUIContent("Inside", "Keep the whole pattern on the fabric side of the edge."),
            new GUIContent("Centred", "Put half the pattern on each side of the edge."),
            new GUIContent("Outside", "Place the whole pattern beyond the edge. The canvas flips vertically to show how it will look.")
        };
        private static readonly GUIContent[] Guides = {
            new GUIContent("Below", "Show the edge guide behind the artwork. Paint can cover it."),
            new GUIContent("Above", "Show the edge guide on top so you can see it through the artwork."),
            new GUIContent("Hidden", "Hide the edge guide and its labels. The pattern stays in place.")
        };
        private static readonly GUIContent[] Views = {
            new GUIContent("Straight", "Check how the repeats meet along a straight edge."),
            new GUIContent("Curved", "See how the pattern follows a curved hem."),
            new GUIContent("Corner", "Check how the repeats look where the edge turns a corner.")
        };
        private static readonly GUIContent[] Backgrounds = {
            new GUIContent("Dark", "Use a dark background to see pale details. The background stays out of the saved pattern."),
            new GUIContent("Light", "Use a light background to see dark details. The background stays out of the saved pattern."),
            new GUIContent("Checkerboard", "Show a checkerboard behind the pattern to spot transparent areas."),
            new GUIContent("Custom", "Pick a background that matches your fabric. This only changes the preview.")
        };

        private static readonly string[] ImageFields = {
            "Set the distance in pixels from the left edge of the repeat to the centre of the image.",
            "Set the distance in pixels from the top of the repeat to the centre of the image.",
            "Enter how wide the image should be in pixels. Keep proportions also adjusts the height.",
            "Enter how tall the image should be in pixels. Keep proportions also adjusts the width."
        };

        private string SizeHint()
        {
            if(tab==1)return "Choose how wide an area the brush reshapes. Scroll over the canvas to change the size.";
            if(tool==6)return "Set the size of one stamp. Scroll over the canvas to resize it before clicking, or drag to stretch it.";
            if(tool==1)return "Change the width of the eraser. Scroll over the canvas to resize it.";
            if(filled && (tool==4 || tool==5))return "With Filled on, Size controls how wide a soft edge can be. Raise Softness to see the effect.";
            return "Set the thickness of the stroke. Scroll over the canvas to change it, or hold Shift and scroll over the controls.";
        }

        private static int BorderChoices(int index,GUIContent[] options,UiTheme theme)
        {
            int choice=GUILayout.Toolbar(index,options,theme.BakeSetting);
            UiExplanations.HintToolbar(options);
            return choice;
        }

        // Only handles receive help inside the artwork. Keep the stamping area clear
        // when hovering to line up a mark or checking the brush size.
        private void HandleHints()
        {
            if(!explanations || Event.current.type!=EventType.Repaint || mouse!=0 || picker.IsOpen)return;
            Vector2 point=Event.current.mousePosition;
            if(point.y<imageArea.y-19 || point.y>=imageArea.yMax+19)return;
            if(Canvas.Placing)
            {
                BorderPlacement pose=Canvas.Pose;
                for(int i=Canvas.Wrap?-1:0;i<=(Canvas.Wrap?2:0);i++)
                {
                    if(!FrameVisible(pose,i))continue;
                    for(int n=0;n<8;n++)
                        HandleHint(ScreenPoint(pose.Point(U[n],V[n]),i), "Drag this square to resize the image. Turn off Keep proportions to stretch it freely.");
                }
            }
            else if(curveBase!=null && tab==0 && tool==3)
                for(int i=-1;i<=2;i++)HandleHint(ScreenPoint(control,i),"Drag the pink square to change the bend of the curve.");
        }

        private static void HandleHint(Vector2 centre,string hint)
        {
            UiExplanations.HintRect(new Rect(centre.x-5,centre.y-5,10,10),hint,true);
        }
    }
}
