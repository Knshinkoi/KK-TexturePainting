using System;
using UnityEngine;

namespace ClothingFitPreview
{
    internal enum ToolCursorKind
    {
        Paint, Eraser, Smear, Select, SelectAdd, SelectRemove, Smooth,
        Drag, DragHeld, Move, Rotate, Camera, Eyedropper,
        MirrorPosition, RaiseRelief, RecessRelief, StrengthenDetail, WeakenDetail,
        TargetVisibility, LayerLocked, LayerHidden, Processing, TiledBlocked,
        Scale, SelectColor, SelectColorAdd, SelectColorRemove, ProtectMesh,
        AllowFitting, ExtraStretching, GrowShape, ShrinkShape, PaintDisabled,
        Blur, // By Claude (0.43.55)
        Path, // By Claude (0.43.62)
        OutsideSelection, Warning, // By Claude (0.50.279)
        // By Claude (0.50.287): see ToolCursorBadgeModes.cs. The order matters: erase follows paint, and each
        // way of selecting is followed by its add and remove icons.
        PaintLine, PaintCurve, PaintSpray, PaintRectangle, PaintEllipse, PaintBrushShape, PaintBucket,
        EraseLine, EraseCurve, EraseSpray, EraseRectangle, EraseEllipse, EraseBrushShape, EraseBucket,
        CloneStamp, CloneSource, NormalsBrush,
        SelectBrush, SelectBrushAdd, SelectBrushRemove, SelectBox, SelectBoxAdd, SelectBoxRemove,
        SelectFace, SelectFaceAdd, SelectFaceRemove, SelectIsland, SelectIslandAdd, SelectIslandRemove
    }

    // Small tool reminders accompany, rather than replace, the normal pointer.
    // Glyph pixels are generated once per kind; drawing has no image allocation,
    // input capture, external font dependency, or interaction with the brush footprint.
    internal static partial class ToolCursorBadge
    {
        private const int Side = 56;
        private static readonly Texture2D[] icons = new Texture2D[Enum.GetValues(typeof(ToolCursorKind)).Length];
        private static Texture2D blockedIcon, paintIndicator;
        private static readonly Color Light = new Color(.94f, .98f, 1, 1);
        private static readonly Color Dark = new Color(.025f, .045f, .065f, 1);
        private static readonly Color Accent = new Color(.25f, .9f, 1, 1);
        private static readonly Vector2[] BrushTip = Points(3,24, 5,17, 9,14, 13,18, 10,22);
        private static readonly Vector2[] Eraser = Points(3,17, 15,5, 25,15, 15,25, 10,25);
        private static readonly Vector2[] Arrow = Points(5,3, 5,22, 10,18, 13,25, 17,23, 14,17, 23,17);

        // bounds: the part of the view it has to stay in, in the coordinates of 'pointer'. By Claude (0.50.288)
        internal static void Draw(Vector2 pointer, Rect bounds, ToolCursorKind kind, bool blocked = false, ToolCursorKind? marker = null, int percentage = -1)
        {
            if (Event.current == null || Event.current.type != EventType.Repaint) return;
            int index = (int)kind;
            if (index < 0 || index >= icons.Length) return;
            bool whole = blocked && IsModeIcon(kind); // By Claude (0.50.287): one picture with its sign
            if (!whole && !icons[index]) icons[index] = Create(kind, false);
            if (blocked && !whole && !blockedIcon) blockedIcon = Create(kind, true);
            Color previous = GUI.color;
            try
            {
                GUI.color = Color.white;
                Rect rect = PointerSpace.Block(pointer, bounds, marker.HasValue && !blocked, !blocked && kind == ToolCursorKind.TargetVisibility && percentage >= 0);
                rect.width = rect.height = PointerSpace.IconSize;
                GUI.DrawTexture(rect, whole ? BlockedMode(kind) : icons[index], ScaleMode.StretchToFill, true);
                if (whole) return;
                if (blocked) GUI.DrawTexture(rect, blockedIcon, ScaleMode.StretchToFill, true);
                else if (marker.HasValue)
                {
                    int mark = (int)marker.Value;
                    if (mark >= 0 && mark < icons.Length)
                    {
                        if (!icons[mark]) icons[mark] = Create(marker.Value, false);
                        // Leave the percentage label below the main icon clear.
                        GUI.DrawTexture(new Rect(rect.xMax+3,rect.yMax-5,18,18),icons[mark],ScaleMode.StretchToFill,true);
                    }
                }
                if (!blocked && kind == ToolCursorKind.TargetVisibility && percentage >= 0)
                    DrawVisibilityValue(rect,percentage);
            }
            finally { GUI.color = previous; }
        }

        internal static void DrawPaintIndicator(Rect bounds)
        {
            if (Event.current.type != EventType.Repaint) return;
            if (!paintIndicator) paintIndicator=Create(ToolCursorKind.Paint,false,true);
            GUI.DrawTexture(bounds, paintIndicator, ScaleMode.ScaleToFit, true);
        }

        private static Texture2D Create(ToolCursorKind kind, bool blocked, bool indicator=false)
        {
            var texture = new Texture2D(Side, Side, TextureFormat.RGBA32, false);
            texture.name = "Clothing Fit cursor " + (blocked ? "unavailable" : kind.ToString());
            texture.hideFlags = HideFlags.HideAndDontSave;
            texture.filterMode = FilterMode.Bilinear;
            texture.wrapMode = TextureWrapMode.Clamp;
            var pixels=BuildPixels(kind, blocked);
            if (indicator)
            {
                texture.name="Clothing Fit paint indicator";
                for(int i=0;i<pixels.Length;i++)
                    if(pixels[i].b>100)pixels[i]=new Color32(245,152,198,pixels[i].a);
            }
            texture.SetPixels32(pixels); texture.Apply(false, true);
            return texture;
        }

        // Pure raster math also permits a contact-sheet check outside the game.
        internal static Color32[] BuildPixels(ToolCursorKind kind, bool blocked)
        {
            var pixels = new Color32[Side * Side];
            for (int y = 0; y < Side; y++) for (int x = 0; x < Side; x++)
            {
                Vector2 p = new Vector2((x + .5f) * .5f, (y + .5f) * .5f);
                Color color;
                if (IsModeIcon(kind)) color = ModePixel(kind, p, blocked); // By Claude (0.50.287)
                else if (blocked) color = Sign(p, false, true);
                else
                {
                    float distance = Distance(kind, p);
                    color = distance <= 0 ? Light : Dark;
                    color.a = Clamp((1.15f - distance) * 2);
                    if (distance <= 0)
                    {
                        if ((kind == ToolCursorKind.Paint || kind == ToolCursorKind.PaintDisabled) && p.y > 15) color = Accent;
                        if (kind == ToolCursorKind.Eraser && p.x + p.y < 29) color = new Color(1, .57f, .75f, 1);
                        if (kind == ToolCursorKind.Eyedropper && p.y > 14 && Segment(p, 6,22,18,10) < 1) color = Accent;
                        if (kind == ToolCursorKind.Camera)
                        {
                            float lens = Circle(p, 14,15,5.2f);
                            if (lens < 0) color = lens < -1.2f ? Accent : Dark;
                        }
                        color = ContextColor(kind,p,color);
                    }
                    if (kind == ToolCursorKind.SelectAdd || kind == ToolCursorKind.SelectRemove ||
                        kind == ToolCursorKind.SelectColorAdd || kind == ToolCursorKind.SelectColorRemove ||
                        kind == ToolCursorKind.StrengthenDetail || kind == ToolCursorKind.WeakenDetail)
                    {
                        Color sign = Sign(p, kind == ToolCursorKind.SelectAdd || kind == ToolCursorKind.SelectColorAdd || kind == ToolCursorKind.StrengthenDetail, false);
                        color = Over(color, sign);
                    }
                    if (kind == ToolCursorKind.TiledBlocked || kind == ToolCursorKind.OutsideSelection)
                        color = Over(color,Sign(p,false,true));
                    if (kind == ToolCursorKind.PaintDisabled)
                    {
                        // Cross the brush itself: painting is off, while the
                        // adjacent mirror-position arrows still describe moving.
                        float slash=Segment(p,4,4,24,24);
                        Color strike=slash<=1.2f?RemoveColor:Dark;
                        strike.a=Clamp((2.3f-slash)*2);
                        color=Over(color,strike);
                    }
                }
                pixels[(Side - y - 1) * Side + x] = color;
            }
            return pixels;
        }

        private static float Distance(ToolCursorKind kind, Vector2 p)
        {
            switch (kind)
            {
                case ToolCursorKind.Paint:
                    return Min(Polygon(p, BrushTip), Segment(p, 10,16,23,3) - 1.65f);
                case ToolCursorKind.Eraser: return Polygon(p, Eraser);
                case ToolCursorKind.Select:
                case ToolCursorKind.SelectAdd:
                case ToolCursorKind.SelectRemove: return Polygon(p, Arrow);
                case ToolCursorKind.Eyedropper:
                    return Min(Segment(p, 6,22,18,10) - 1.8f,
                        Min(Segment(p, 20,8,24,4) - 2.8f, Segment(p, 16,7,23,14) - 1.15f));
                case ToolCursorKind.Smear:
                    return Min(Segment(p, 10,20,22,6) - 3.1f,
                        Min(Segment(p, 8,21,4,21) - .8f, Min(Segment(p, 6,16,3,16) - .8f, Segment(p, 13,25,6,25) - .8f)));
                case ToolCursorKind.Blur:
                    // By Claude (0.43.55): a drop (round bottom, pointed top).
                    return Min(Circle(p, 15, 19, 7f), Polygon(p, Points(15,3.5f, 8.6f,16.5f, 21.4f,16.5f)));
                case ToolCursorKind.Path:
                    // By Claude (0.43.62): a curved line between two square points.
                    float curve = 100;
                    for (int i = 0; i < 12; i++)
                    {
                        float a = i / 12f, b = (i + 1) / 12f;
                        curve = Min(curve, Segment(p, PathX(a), PathY(a), PathX(b), PathY(b)) - 1.1f);
                    }
                    return Min(curve, Min(Box(p, 2,19,8,25,.6f), Box(p, 20,5,26,11,.6f)));
                case ToolCursorKind.Smooth:
                    float waves = 100;
                    for (int row = 0; row < 3; row++) for (int i = 0; i < 12; i++)
                    {
                        float a = 3 + i * 1.8f, b = a + 1.8f;
                        float ya = 7 + row * 7 + 1.7f * (float)Math.Sin((a - 3) * .35f);
                        float yb = 7 + row * 7 + 1.7f * (float)Math.Sin((b - 3) * .35f);
                        waves = Min(waves, Segment(p, a,ya,b,yb) - .9f);
                    }
                    return waves;
                case ToolCursorKind.Drag:
                    return Min(Box(p, 9,12,22,25,2), Min(Segment(p, 10,15,10,5) - 1.4f,
                        Min(Segment(p, 14,14,14,3) - 1.4f, Min(Segment(p, 18,14,18,4) - 1.4f,
                        Min(Segment(p, 22,16,22,7) - 1.4f, Segment(p, 10,21,4,14) - 1.8f)))));
                case ToolCursorKind.DragHeld:
                    return Min(Box(p, 7,11,23,25,2), Min(Segment(p, 8,14,8,9) - 1.6f,
                        Min(Segment(p, 12,12,12,7) - 1.6f, Min(Segment(p, 16,12,16,7) - 1.6f,
                        Min(Segment(p, 20,14,20,9) - 1.6f, Segment(p, 9,20,4,16) - 2f)))));
                case ToolCursorKind.Move:
                    return Min(Segment(p, 14,3,14,25) - 1,
                        Min(Segment(p, 3,14,25,14) - 1, Min(
                        Min(Segment(p, 14,3,10,7), Segment(p, 14,3,18,7)) - 1,
                        Min(Min(Segment(p, 14,25,10,21), Segment(p, 14,25,18,21)) - 1,
                        Min(Min(Segment(p, 3,14,7,10), Segment(p, 3,14,7,18)) - 1,
                            Min(Segment(p, 25,14,21,10), Segment(p, 25,14,21,18)) - 1)))));
                case ToolCursorKind.Rotate:
                    float arc = 100;
                    for (int i = 0; i < 28; i++)
                    {
                        double a = (-55 + i * 10) * Math.PI / 180, b = a + Math.PI / 18;
                        arc = Min(arc, Segment(p, 14 + 9 * (float)Math.Cos(a),14 + 9 * (float)Math.Sin(a),
                            14 + 9 * (float)Math.Cos(b),14 + 9 * (float)Math.Sin(b)) - 1.1f);
                    }
                    return Min(arc, Min(Segment(p, 19,6,24,7), Segment(p, 19,6,20,11)) - 1.1f);
                case ToolCursorKind.Camera: return Min(Box(p, 3,8,25,23,1.2f), Box(p, 9,4,18,10,.8f));
                default: return ContextDistance(kind,p);
            }
        }

        private static Color Sign(Vector2 p, bool add, bool blocked)
        {
            float distance = Circle(p, 22,22,5.2f);
            if (distance > 1) return Color.clear;
            Color color = distance < 0 ? (blocked || !add ? new Color(.85f,.17f,.25f,1) : new Color(.12f,.65f,.4f,1)) : Dark;
            color.a = Clamp((1 - distance) * 2);
            bool mark = blocked ? Segment(p,19,19,25,25)<.85f : Segment(p,19,22,25,22)<.85f || (add && Segment(p,22,19,22,25)<.85f);
            if (mark) color = Light;
            return color;
        }
        private static Color Over(Color under, Color over)
        {
            float alpha = over.a + under.a * (1 - over.a);
            if (alpha <= 0) return Color.clear;
            return new Color((over.r * over.a + under.r * under.a * (1 - over.a)) / alpha,
                (over.g * over.a + under.g * under.a * (1 - over.a)) / alpha,
                (over.b * over.a + under.b * under.a * (1 - over.a)) / alpha, alpha);
        }
        private static float Circle(Vector2 p, float x, float y, float radius)
        { float dx=p.x-x,dy=p.y-y; return (float)Math.Sqrt(dx*dx+dy*dy)-radius; }
        private static float Box(Vector2 p, float x0, float y0, float x1, float y1, float rounding)
        {
            float x=Math.Abs(p.x-(x0+x1)*.5f)-(x1-x0)*.5f+rounding;
            float y=Math.Abs(p.y-(y0+y1)*.5f)-(y1-y0)*.5f+rounding;
            return (float)Math.Sqrt(Math.Max(x,0)*Math.Max(x,0)+Math.Max(y,0)*Math.Max(y,0))+Math.Min(Math.Max(x,y),0)-rounding;
        }
        private static float Segment(Vector2 p, float ax, float ay, float bx, float by)
        {
            float dx=bx-ax,dy=by-ay,den=dx*dx+dy*dy;
            float t=den==0?0:Clamp(((p.x-ax)*dx+(p.y-ay)*dy)/den);
            float x=p.x-ax-t*dx,y=p.y-ay-t*dy; return (float)Math.Sqrt(x*x+y*y);
        }
        private static Vector2[] Points(params float[] values)
        {var result=new Vector2[values.Length/2];for(int i=0;i<result.Length;i++)result[i]=new Vector2(values[i*2],values[i*2+1]);return result;}
        private static float Polygon(Vector2 p, Vector2[] points)
        {
            float distance=100;bool inside=false;
            for(int i=0,j=points.Length-1;i<points.Length;j=i++)
            {
                Vector2 a=points[j],b=points[i];distance=Min(distance,Segment(p,a.x,a.y,b.x,b.y));
                if((a.y>p.y)!=(b.y>p.y)&&p.x<(b.x-a.x)*(p.y-a.y)/(b.y-a.y)+a.x)inside=!inside;
            }
            return inside?-distance:distance;
        }
        private static float Min(float a,float b){return a<b?a:b;}
        // By Claude (0.43.62): the Path icon's curve, from (5,22) bending toward (7,4) to (23,8).
        private static float PathX(float t){float u=1-t;return u*u*5+2*u*t*7+t*t*23;}
        private static float PathY(float t){float u=1-t;return u*u*22+2*u*t*4+t*t*8;}
        private static float Clamp(float value){return value<0?0:value>1?1:value;}
        internal static void ReleaseAll()
        {
            for(int i=0;i<icons.Length;i++){if(icons[i])UnityEngine.Object.Destroy(icons[i]);icons[i]=null;}
            if(blockedIcon)UnityEngine.Object.Destroy(blockedIcon);blockedIcon=null;
            if(paintIndicator)UnityEngine.Object.Destroy(paintIndicator);paintIndicator=null;
            ReleaseToolbarIcons(); // By Claude (0.43.27)
            ReleaseModeIcons(); // By Claude (0.50.287)
        }
    }
}
