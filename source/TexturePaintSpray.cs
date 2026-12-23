using System;
using System.Collections.Generic;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.96): Spray for the Paint and Eraser tools. While the click is held,
    // small copies of the current brush (round or image, with its shape, aspect, softness,
    // color and opacity) land at random spots inside the brush circle, even when the
    // pointer stands still. Each spot is placed on the model under it (3D, one or several
    // meshes, mirror) or on the 2D view. One hold is one stroke, so one Undo.
    internal sealed partial class TexturePaintingPanel
    {
        private float sprayDot = .2f, sprayRate = 30f, spraySizeVariation = .3f, sprayOpacityVariation, sprayRotation = 180f, sprayBunch;
        private float sprayCarry, sprayLastTime;
        private Vector2 sprayPointer, sprayCenter;
        private readonly System.Random sprayRandom = new System.Random();
        private const int SprayMostPerFrame = 32;

        // Spray replaces the normal stroke for Paint and Eraser.
        private bool Spraying { get { return DrawingTool && drawMode == DrawMode.Spray; } }

        private float SprayUnit() { return (float)sprayRandom.NextDouble(); }

        // The first dot lands at once; the rest follow the chosen amount per second.
        private void SprayBegin(Vector2 pointer)
        {
            sprayPointer = sprayCenter = pointer;
            PenStrokeStart(pointer);
            sprayCarry = 1f; sprayLastTime = Time.realtimeSinceStartup;
        }

        // Amount sets the rate. Pressure affects each dot through the chosen settings.
        private int SprayDue()
        {
            float now = Time.realtimeSinceStartup, elapsed = Mathf.Clamp(now - sprayLastTime, 0f, .25f);
            sprayLastTime = now;
            sprayCarry += sprayRate * elapsed;
            int due = Mathf.Min(SprayMostPerFrame, Mathf.FloorToInt(sprayCarry));
            sprayCarry -= due;
            if (sprayCarry > SprayMostPerFrame) sprayCarry = SprayMostPerFrame;
            return due;
        }

        // A random dot: its size (fraction of the brush), where it lands inside the circle
        // (fraction of the brush radius), its turn in degrees and its opacity factor.
        private void SprayDot(out float size, out Vector2 offset, out float turn, out float strength)
        {
            size = Mathf.Clamp(sprayDot, .02f, 1f) * (1f - Mathf.Clamp01(spraySizeVariation) * SprayUnit());
            // Even spread: radius = sqrt(u). Bunched: a higher power keeps more dots near the middle.
            float reach = Mathf.Pow(SprayUnit(), .5f + 1.5f * Mathf.Clamp01(sprayBunch)) * Mathf.Max(0f, 1f - size);
            float angle = SprayUnit() * Mathf.PI * 2f;
            offset = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * reach;
            turn = (SprayUnit() * 2f - 1f) * Mathf.Clamp(sprayRotation, 0f, 180f);
            strength = Mathf.Max(.02f, 1f - Mathf.Clamp01(sprayOpacityVariation) * SprayUnit());
        }

        // Called every frame (Tick): sprays on the model while the 3D stroke is held.
        private void TickSpray()
        {
            if (!gesture || canvasStroke || !Spraying || !active || !enabled || surface == null || AltKey.Held) return;
            if (!Input.GetMouseButton(0)) return;
            sprayCenter = FollowStroke(sprayPointer);
            int due = SprayDue();
            if (due <= 0 || jobs.Count >= 96) return;
            Attempt(delegate { QueueSprayDots(sprayCenter, due); });
        }

        private void QueueSprayDots(Vector2 center, int count)
        {
            Camera camera = Camera.main; if (!camera || surface == null) return;
            float pen = SmoothingStroke ? follower.Pressure : PenPressure.Current;
            float dotScale = PenPressure.SizeScale(pen);
            var samples = new List<PaintSample>();
            for (int i = 0; i < count; i++)
            {
                float size, turn, strength; Vector2 offset;
                SprayDot(out size, out offset, out turn, out strength);
                // GUI y grows downward; flip so offsets match the circle drawn on screen.
                Vector2 screen = center + new Vector2(offset.x, -offset.y) * radius;
                if (PointerOverPaintUi(screen)) continue;
                TexturePaintSurface.Hit hit; if (!PaintRaycast(camera, screen, out hit)) continue;
                float worldRadius = WorldRadius(camera, hit.Point) * size * dotScale;
                TexturePaintSurface owner = surface; TexturePaintDocument ownerDoc = document;
                if (PaintAcrossCheckedMeshes) { owner = multiHitSurface; ownerDoc = null; foreach (var t in multiTargets) if (t.Surface == owner) { ownerDoc = t.Document; break; } }
                var thin = WorldPaintDab(worldRadius, owner, hit.Face, ownerDoc);
                Quaternion rotate = Quaternion.AngleAxis(brushRotation + turn, camera.transform.forward);
                Vector3 right = rotate * camera.transform.right, up = rotate * camera.transform.up;
                var dab = new PaintSample { Hit = hit, OwnerSurface = owner, View = camera.transform.position, Radius = thin.Radius, Fade = thin.Fade, StableRound = thin.StableRound, LiningOnly = thin.LiningOnly, LiningMaximum = thin.LiningMaximum, Right = right, Up = up, Delta = Vector3.zero };
                ApplyPen(ref dab, pen); dab.OpacityScale *= strength; samples.Add(dab);
                if (showMirror) // By Claude (0.50.2): also across several meshes
                {
                    TexturePaintSurface.Hit mirror; TexturePaintSurface mirrorOwner;
                    if (MirrorDabHit(hit, worldRadius, out mirror, out mirrorOwner, brushSource:owner))
                    {
                        var mirrored = new PaintSample { Hit = mirror, OwnerSurface = PaintAcrossCheckedMeshes ? mirrorOwner : null, View = TexturePaintSurface.ReflectPoint(camera.transform.position, MirrorOrigin, MirrorNormal), Radius = thin.Radius, Fade = thin.Fade, StableRound = thin.StableRound, LiningOnly = thin.LiningOnly, LiningMaximum = thin.LiningMaximum,
                            Right = TexturePaintSurface.ReflectDirection(right, MirrorNormal), Up = TexturePaintSurface.ReflectDirection(up, MirrorNormal), Delta = Vector3.zero };
                        ApplyPen(ref mirrored, pen); mirrored.OpacityScale *= strength; samples.Add(mirrored);
                    }
                }
            }
            if (samples.Count == 0) return;
            float feather = brushShape == null && Mathf.Abs(brushAspect - 1f) > .001f ? 0 : softness;
            if (PaintAcrossCheckedMeshes) jobs.Enqueue(RunMultiSamples(samples, WorldBrushColor, MultiPaintsMainColor && !PaintingMask ? 7 : ChannelBits, flow, opacity, feather, StrokeErases, StrokeShape(true),
                MultiPaintsMainColor ? GroupBrushHasColors : UsesOriginalBrushColors, wrapSurface, EffectiveWrapMaximumBend, 0).GetEnumerator());
            else jobs.Enqueue(RunSamples(samples, paintColor, ChannelBits, flow, opacity, feather, StrokeErases, false, StrokeShape(), PrepareCompanion(), wrapSurface, EffectiveWrapMaximumBend, UsesOriginalBrushColors, 0).GetEnumerator());
        }

        // Called on every 2D-view repaint while the canvas stroke is held.
        private void SprayCanvas(Rect viewport, Rect image, Vector2 pointer)
        {
            sprayPointer = pointer;
            sprayCenter = FollowStroke(sprayPointer);
            int due = SprayDue();
            if (due <= 0 || jobs.Count >= 96 || image.height <= 0) return;
            Rect visible = Rect.MinMaxRect(Mathf.Max(viewport.xMin, image.xMin), Mathf.Max(viewport.yMin, image.yMin), Mathf.Min(viewport.xMax, image.xMax), Mathf.Min(viewport.yMax, image.yMax));
            float pen = SmoothingStroke ? follower.Pressure : PenPressure.Current;
            float brush = radius * PenPressure.SizeScale(pen) / image.height;
            var samples = new List<PaintSample>();
            for (int i = 0; i < due; i++)
            {
                float size, turn, strength; Vector2 offset;
                SprayDot(out size, out offset, out turn, out strength);
                Vector2 screen = sprayCenter + new Vector2(offset.x, -offset.y) * radius;
                if (!visible.Contains(screen)) continue;
                Vector3 p = CanvasPoint(screen, image);
                float radians = (brushRotation + turn) * Mathf.Deg2Rad;
                Vector3 right = new Vector3(Mathf.Cos(radians), Mathf.Sin(radians), 0), up = new Vector3(-right.y, right.x, 0);
                var sample = new PaintSample { Hit = new TexturePaintSurface.Hit { Point = p, Normal = Vector3.forward }, Radius = brush * size, View = new Vector3(0, 0, 5), Right = right, Up = up, Delta = Vector3.zero };
                ApplyPen(ref sample, pen); sample.OpacityScale *= strength;
                if (document != null && document.Height > 0) ApplyThinBrush(ref sample, 1f / document.Height);
                samples.Add(sample);
                AppendImageMirrors(samples, sample);
            }
            if (samples.Count == 0) return;
            jobs.Enqueue(CanvasDabs(samples, canvasMesh, canvasCompanion, paintColor, ChannelBits, flow, opacity,
                brushShape == null && Mathf.Abs(brushAspect - 1f) > .001f ? 0 : softness, StrokeErases, false, StrokeShape(), UsesOriginalBrushColors, 0).GetEnumerator());
        }

        // Both Spray modes share the current settings.
        private void DrawSprayOptions(UiTheme theme)
        {
            if (!Spraying) return;
            GUILayout.Space(4);
            GUILayout.Label(new GUIContent("Spray", "Hold the click to keep spraying small copies of the current brush at random spots inside the brush circle. Move to spray along the way. One hold is one Undo."), theme.LayerSliderLabel);
            PairBegin();
            sprayDot = PaintSlider("Dot size", sprayDot * 100, 2, 100, "% of brush", "How big each sprayed copy of the brush is, compared with the brush circle. The brush size slider sets the spray area.", theme, false) / 100;
            PairNext();
            sprayRate = PaintSlider("Amount", sprayRate, 1, 200, " dots per second", "How many dots land each second. Pen pressure can change their size or strength independently.", theme, false);
            PairEnd();
            PairBegin();
            spraySizeVariation = PaintSlider("Size variation", spraySizeVariation * 100, 0, 100, "%", "Make some dots smaller than the dot size, for a more natural spray. 0% keeps every dot the same size.", theme, false) / 100;
            PairNext();
            sprayOpacityVariation = PaintSlider("Opacity variation", sprayOpacityVariation * 100, 0, 100, "%", "Make some dots fainter than others. 0% paints every dot at the stroke opacity.", theme, false) / 100;
            PairEnd();
            PairBegin();
            sprayRotation = PaintSlider("Random rotation", sprayRotation, 0, 180, "°", "Turn each dot by a random angle up to this much, either way. Matters for image brushes (stars, flowers, letters); a round brush looks the same.", theme, false);
            PairNext();
            sprayBunch = PaintSlider("Bunch toward center", sprayBunch * 100, 0, 100, "%", "0% spreads the dots evenly over the brush circle. Higher values gather more dots near the middle, like an airbrush.", theme, false) / 100;
            PairEnd();
        }
    }
}
