using System;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private readonly StampFitHoverState directStampFitHover = new StampFitHoverState();
        private readonly StampFitHoverState mirroredStampFitHover = new StampFitHoverState();

        private sealed class StampFitHoverState : IDisposable
        {
            internal readonly TexturePaintStampFitWorker Worker = new TexturePaintStampFitWorker();
            internal readonly WrapPreviewState Outline = new WrapPreviewState();
            internal StampHoverKey Key, OutlineKey;
            internal TexturePaintStampFitWork Work;
            internal int Since, OutlineAt;
            internal bool Attempted;

            internal bool HasPatch
            {
                get { return Work != null && Work.IsCompleted && !Work.IsCancelled && Work.Result != null; }
            }

            internal void CancelRequest()
            {
                Worker.Cancel();
                Key = null;
                Work = null;
                Attempted = false;
            }

            internal void ClearOutline()
            {
                OutlineKey = null;
                Outline.Lines.Clear();
                Outline.Selection.Clear();
            }

            internal void Reset()
            {
                CancelRequest();
                ClearOutline();
            }

            internal void DiscardUnfinished()
            {
                if (Key != null && !HasPatch) Reset();
            }

            public void Dispose()
            {
                Reset();
                Worker.Dispose();
            }
        }

        private void DrawStampFitOption()
        {
            const string label = "Alternative image stamp wrapping";
            const string help = "Fit each image or text stamp around folds. Pause over the mesh to see the fitted outline. 3D Mirror also fits the reflected stamp to its matching surface. Enable Show brush coverage on the mesh for the fitted outlines. Difficult spots can use your usual wrap settings. Starts off.";
            bool available = CanFitImageStamp;
            string hint = help;
            if (!available)
            {
                if (brushShape == null) hint = "Choose an image or text brush to use this setting. " + help;
                else if (Spraying) hint = "Turn off Spray to fit individual stamps. " + help;
                else if (IsNormalTarget) hint = "Normal maps use the usual wrap. Choose a color texture to fit individual stamps. " + help;
                else if (!PaintAcrossCheckedMeshes && paintOvertex1 && mode == 0 && !mainTransparency && document != null && document.Companion != null)
                    hint = "Turn off Paint overtex1 too to fit stamps to the main body texture on its own. " + help;
                else hint = "Use Paint or Eraser in the 3D view to fit individual stamps. " + help;
            }
            bool wasEnabled = GUI.enabled;
            bool value;
            try
            {
                GUI.enabled = wasEnabled && available;
                value = ExplainedGUILayout.Toggle(alternativeStampWrapping, new GUIContent(label,hint));
            }
            finally { GUI.enabled = wasEnabled; }
            if (!available)
            {
                UiExplanations.RememberLabel(label,hint);
                UiExplanations.HintLastControl();
            }
            if (value != alternativeStampWrapping)
            {
                alternativeStampWrapping = value;
                CancelStampFitHover();
            }
        }

        // Check the actual float values, rather than Unity's approximate vector
        // equality. A near match is useful to the eye but cannot own a new stamp.
        private sealed class StampHoverKey
        {
            internal TexturePaintSurface Geometry;
            internal MultiWrapGeometry Shared;
            internal Vector3[] Positions;
            internal int[] Triangles;
            internal BrushSurface CapturedSurface;
            internal PaintCutout Cutout;
            internal int Revision, Face, Side;
            internal Vector3 Point, Normal, Right, Up;
            internal float Radius, Aspect, MaximumBend, Corner, Seam;
            internal TextureBrushShape Brush;
            internal bool Flipped;

            internal bool Matches(TexturePaintSurface geometry, MultiWrapGeometry shared, TexturePaintSurface.Hit hit, float radius,
                Vector3 right, Vector3 up, float bend, TextureBrushShape brush, int side, float aspect, bool flipped)
            {
                return Geometry == geometry && Shared == shared && CapturedSurface == geometry.Surface && geometry.Surface != null &&
                    Revision == geometry.Surface.Revision && Cutout == geometry.Surface.Cutout &&
                    Positions == geometry.Positions && Triangles == geometry.Triangles &&
                    Face == hit.Face && Equal(Point,hit.Point) && Equal(Right,right) && Equal(Up,up) &&
                    Radius == radius && MaximumBend == bend && Corner == TexturePaintWrapTopology.MaximumCorner &&
                    Seam == TexturePaintWrapTopology.SeamJoinDistance && Brush == brush && Flipped == flipped &&
                    Side == side && Aspect == aspect;
            }

            // A pose refresh can invalidate the exact chart without moving the
            // brush in any visible way. Only the already drawn lines can survive it.
            internal bool MatchesOutline(TexturePaintSurface geometry, MultiWrapGeometry shared, TexturePaintSurface.Hit hit,
                float radius, Vector3 right, Vector3 up, float bend, TextureBrushShape brush, float aspect, bool flipped)
            {
                if (Geometry != geometry || CapturedSurface != geometry.Surface || Cutout != geometry.Surface.Cutout ||
                    Positions != geometry.Positions || Triangles != geometry.Triangles || Brush != brush || Side != brush.Side ||
                    MaximumBend != bend || Corner != TexturePaintWrapTopology.MaximumCorner || Seam != TexturePaintWrapTopology.SeamJoinDistance ||
                    Aspect != aspect || Flipped != flipped) return false;
                float drift = Mathf.Max(1e-6f, radius * .015f);
                return Mathf.Abs(Radius - radius) <= drift && (Point - hit.Point).sqrMagnitude <= drift * drift &&
                    Vector3.Dot(Normal, hit.Normal) >= .995f &&
                    (Right - right).sqrMagnitude <= 1e-5f && (Up - up).sqrMagnitude <= 1e-5f &&
                    (Shared == shared || (Shared != null && Shared.SamePreviewReceivers(shared, drift)));
            }

            private static bool Equal(Vector3 a, Vector3 b) { return a.x==b.x && a.y==b.y && a.z==b.z; }
        }

        private void CancelStampFitHover()
        {
            directStampFitHover.Reset();
            mirroredStampFitHover.Reset();
        }

        private void DisposeStampFitHover()
        {
            directStampFitHover.Dispose();
            mirroredStampFitHover.Dispose();
        }

        private bool TryTakeStampHoverPatch(StampFitHoverState preview, TexturePaintSurface geometry, TexturePaintSurface.Hit hit, float size,
            Vector3 right, Vector3 up, float maximumBend, TextureBrushShape shape, float aspect,
            MultiWrapGeometry shared, out TexturePaintWrapPatch patch)
        {
            patch = null;
            if (preview.Key == null || shape == null || !preview.HasPatch ||
                !preview.Key.Matches(geometry,shared,hit,size,right,up,maximumBend,
                    brushShape,shape.Side,aspect,brushFlipped)) return false;
            patch = preview.Work.Result;
            preview.Reset();
            return true;
        }

        private const int StampOutlineRefreshMs = 550;

        private bool DrawStampFitHover(Camera camera, TexturePaintSurface owner, TexturePaintSurface.Hit hit,
            float size, Vector3 right, Vector3 up, MultiWrapGeometry shared = null, bool mirrored = false)
        {
            if (owner.Surface == null) return false;
            StampFitHoverState preview = mirrored ? mirroredStampFitHover : directStampFitHover;
            int now = Environment.TickCount;
            float bend = EffectiveWrapMaximumBend;
            bool exact = preview.Key != null && preview.Key.Matches(owner,shared,hit,size,right,up,bend,
                brushShape,brushShape.Side,brushAspect,brushFlipped);
            if (!exact)
            {
                bool nearby = preview.Key != null && preview.Key.MatchesOutline(owner,shared,hit,size,right,up,bend,
                    brushShape,brushAspect,brushFlipped);
                if (nearby && preview.HasPatch) ReadyStampOutline(preview, owner, now);
                // A tiny pose change can arrive while the fit works. Let a usable
                // calculation finish instead of cancelling it on every repaint.
                if (!nearby || preview.Work == null || preview.Work.IsCompleted)
                {
                    preview.CancelRequest();
                    if (!nearby)
                    {
                        preview.ClearOutline();
                        preview.Since = now;
                    }
                    preview.Key = new StampHoverKey {
                        Geometry=owner, Shared=shared, CapturedSurface=owner.Surface, Positions=owner.Positions, Triangles=owner.Triangles,
                        Cutout=owner.Surface.Cutout, Revision=owner.Surface.Revision, Face=hit.Face, Point=hit.Point, Normal=hit.Normal,
                        Right=right, Up=up, Radius=size, MaximumBend=bend, Aspect=brushAspect, Brush=brushShape, Side=brushShape.Side,
                        Flipped=brushFlipped, Corner=TexturePaintWrapTopology.MaximumCorner, Seam=TexturePaintWrapTopology.SeamJoinDistance
                    };
                }
            }
            if (!preview.Attempted && unchecked((uint)(now-preview.Since)) >= WrapPreviewIntervalMs)
            {
                preview.Attempted = true;
                StampHoverKey key = preview.Key;
                var request = CaptureStampFit(owner, hit, key.Radius, key.Right, key.Up, bend, brushShape, brushAspect, shared);
                if (request != null) preview.Work = preview.Worker.Queue(request);
            }
            if (preview.HasPatch) ReadyStampOutline(preview, owner, now);
            // Keep the last fitted outline through a short refresh. Real changes
            // to the receiver or brush still draw the usual live silhouette.
            WrapPreviewState fittedOutline = preview.Outline;
            if (preview.OutlineKey == null || unchecked((uint)(now-preview.OutlineAt)) > StampOutlineRefreshMs ||
                !MatchesStampOutlineSelection(fittedOutline, owner, shared) ||
                !preview.OutlineKey.MatchesOutline(owner,shared,hit,size,right,up,bend,brushShape,brushAspect,brushFlipped))
            {
                preview.ClearOutline();
                return false;
            }
            Color color = mirrored ? mirrorColor : tool == 1 ? Color.white : WorldBrushColor;
            var shift = WrappedCursorOffset(camera,owner,preview.OutlineKey.Point,mirrored);
            foreach (WrapLine line in fittedOutline.Lines) DrawWorldLine(camera,line.A,line.B,color,shift);
            return fittedOutline.Lines.Count != 0;
        }

        private bool MatchesStampOutlineSelection(WrapPreviewState outline, TexturePaintSurface owner, MultiWrapGeometry shared)
        {
            bool restricted = shared == null && restrict;
            return outline.Restricted == restricted && (!restricted || outline.Selection.SetEquals(owner.SelectedFaces));
        }

        private void ReadyStampOutline(StampFitHoverState preview, TexturePaintSurface owner, int now)
        {
            StampHoverKey key = preview.Key;
            WrapPreviewState outline = preview.Outline;
            if (preview.OutlineKey != key || !MatchesStampOutlineSelection(outline, owner, key.Shared))
            {
                preview.ClearOutline();
                outline.Restricted = key.Shared == null && restrict;
                if (outline.Restricted) outline.Selection.UnionWith(owner.SelectedFaces);
                outline.Point = key.Point;
                BuildWrappedPreview(outline,preview.Work.Result,key.Radius,key.Shared == null ? null : key.Shared.Geometry);
                preview.OutlineKey = key;
            }
            preview.OutlineAt = now;
        }
    }
}
