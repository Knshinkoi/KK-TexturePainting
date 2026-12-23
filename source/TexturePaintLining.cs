using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal enum LiningMode { Outer, Both, Only }

    internal static class LiningPreferences
    {
        internal const float MaximumMillimeters = 50f;
        private static ConfigEntry<bool> enabled;
        private static ConfigEntry<bool> only;
        private static LiningMode session;
        private static ConfigEntry<float> distance;
        internal static void Initialize(ConfigFile config)
        {
            enabled = config.Bind("Painting", "AlsoPaintLining", false, "Include the nearby lining in 3D Paint and Eraser strokes.");
            only = config.Bind("Painting", "LiningOnly", false, "When lining is enabled, leave the visible side untouched.");
            distance = config.Bind("Painting", "MaximumLiningDistanceMm", 3f, "Maximum distance between the outer fabric and its lining, in millimeters.");
        }
        internal static LiningMode Mode
        {
            get { return enabled == null ? session : !enabled.Value ? LiningMode.Outer :
                only != null && only.Value ? LiningMode.Only : LiningMode.Both; }
            set
            {
                session = value;
                if (only != null) only.Value = value == LiningMode.Only;
                if (enabled != null) enabled.Value = value != LiningMode.Outer;
            }
        }
        internal static bool Enabled { get { return Mode != LiningMode.Outer; } set { Mode = value ? LiningMode.Both : LiningMode.Outer; } }
        internal static bool Only { get { return Mode == LiningMode.Only; } }
        internal static float Millimeters
        {
            get { return distance == null || float.IsNaN(distance.Value) ? 3f : Mathf.Clamp(distance.Value, .1f, MaximumMillimeters); }
            set { if (distance != null) distance.Value = Mathf.Clamp(value, .1f, MaximumMillimeters); }
        }
    }

    // A dab starts on the shell. Its inner impression has its own UV coordinates
    // and brush origin. The gap and the exterior's visibility are checked again
    // at each receiving texel so coverage stops at holes, folds and intervening pieces.
    internal sealed class PaintLining
    {
        internal const float RayBias = .000001f;
        internal const float Facing = .35f;
        internal TexturePaintSurface Outer, Inner;
        internal TexturePaintDocument Document;
        internal TexturePaintSurface.Hit Hit;
        internal Vector3 Outward;
        internal float SignedMaximum;
        internal List<TexturePaintSurface> Checked;
        internal Func<Ray,float,bool> GapBlocked;
        internal TexturePaintSurface.TexelBlocked ShellBlocked;
        internal Vector3 Eye;

        internal static Vector3 Winding(TexturePaintSurface surface, int face)
        {
            Vector3 a,b,c; surface.Surface.GetWorldTriangle(face,out a,out b,out c);
            return TexturePaintGeometryNormals.Unit(Vector3.Cross(b-a,c-a));
        }

        internal bool Accept(int face, Vector3 point, ref BrushSurface.TexelFootprint footprint)
        {
            Vector3 raw = SignedMaximum > 0 ? Outward : -Outward;
            if (Vector3.Dot(Winding(Inner, face),raw) >= -Facing) return false;
            Ray ray = new Ray(point + Outward * RayBias, Outward);
            BrushSurface.Hit shell;
            if (!Outer.Surface.Raycast(ray, Math.Abs(SignedMaximum), out shell) ||
                Vector3.Dot(Winding(Outer,shell.Face),raw) <= Facing) return false;
            float before = shell.Distance - RayBias;
            if (before > 0 && Checked != null)
                foreach (var other in Checked)
                {
                    BrushSurface.Hit obstruction;
                    if (other != Outer && other.Surface.Raycast(ray,before,out obstruction)) return false;
                }
            if (before > 0 && GapBlocked != null && GapBlocked(ray,before)) return false;
            Vector3 delta=shell.Point-Eye;
            float depth=delta.magnitude;
            BrushSurface.Hit first;
            if (depth < RayBias || !Outer.Surface.Raycast(new Ray(Eye,delta/depth),depth+.000015f,out first) ||
                Math.Abs(depth-first.Distance)>.000015f) return false;
            if (ShellBlocked == null) return true;
            var test = footprint; test.Strict = true; test.Receiver = Outer.Surface; test.ReceiverFace = shell.Face;
            return !ShellBlocked(shell.Point,ref test);
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        // Bucket follows connected colors in an image, with no 3D stroke to project.
        private bool LiningTool { get { return DrawingTool && (mode == 0 || mode == 1) && (!DrawingMode || drawMode != DrawMode.Bucket); } }
        private void DrawLining(UiTheme theme, bool offerPreview = true)
        {
            if (!LiningTool) return;
            bool old = GUI.enabled; GUI.enabled = old && !gesture && !Busy && !multiHistory.IsOpen;
            if (LiningPreferences.Enabled || liningNoPair)
            {
                if (offerPreview && LiningPreferences.Enabled)
                    showLiningPreview = GUILayout.Toggle(showLiningPreview, new GUIContent("Preview lining under brush",
                        "Look through the fabric near the pointer while painting in 3D. This shows the lining texture without changing the outside or the exported image."));
                float mm = LiningPreferences.Millimeters;
                GUILayout.Label(new GUIContent("Maximum lining distance: " + mm.ToString("0.0") + " mm",
                    "How far to look under the fabric. Keep this small to avoid reaching the other side of a sleeve."), theme.MeshDetail);
                float next = Mathf.Round(PaintSliderTrack(mm,.1f,LiningPreferences.MaximumMillimeters,theme)*10f)/10f;
                if (Mathf.Abs(next-mm)>.001f) LiningPreferences.Millimeters = next;
            }
            GUI.enabled = old;
        }

        private static readonly GUIContent[] LiningChoices = {
            new GUIContent("Outer only", "Paint or erase the visible surface in 3D. The 2D view always edits texture pixels directly."),
            new GUIContent("Both sides", "Paint or erase the visible fabric and its nearby lining together. For multiple meshes, check both parts of the garment."),
            new GUIContent("Lining only", "Aim at the outside in 3D to paint or erase just underneath it. Shared pixels are protected. For multiple meshes, check both parts of the garment.")
        };
        private bool DrawLiningChip(UiTheme theme, Color accent)
        {
            if (!LiningTool) return false;
            bool old = GUI.enabled; GUI.enabled = old && !gesture && !Busy && !multiHistory.IsOpen;
            int current = (int)LiningPreferences.Mode;
            int choice = LiningToolbar(theme, current, LiningChoices);
            if (choice >= 0 && choice != current)
            {
                LiningPreferences.Mode = (LiningMode)choice;
                if (!LiningPreferences.Only) liningGuards = null;
                liningNoPair = false;
                if (choice != 0 && textureGeometryReady && surface != null && surface.Surface != null)
                    Attempt(delegate { PrepareLining(PaintAcrossCheckedMeshes); });
            }
            GUI.enabled = old;
            return true;
        }

        private PaintLining PairLining(PaintSample dab, bool multi)
        {
            float maximum = dab.LiningMaximum;
            if (maximum <= 0f) return null;
            var outer = dab.OwnerSurface ?? surface;
            if (outer == null || outer.Surface == null) return null;
            Vector3 outward = dab.Hit.Normal;
            Ray into = new Ray(dab.Hit.Point - outward * PaintLining.RayBias,-outward);
            float nearest=maximum;
            var inner = outer;
            var innerDoc=outer == companionSurface ? document.Companion : document;
            TexturePaintSurface.Hit landing=default(TexturePaintSurface.Hit);
            bool found=false;
            List<TexturePaintSurface> checkedPieces=null;
            if (multi)
            {
                var sourceTarget=multiViewTargets.Find(t=>t.Surface==outer);
                if (sourceTarget == null) return null;
                var garment=PaddingGarmentRoot(sourceTarget.Renderer);
                checkedPieces=new List<TexturePaintSurface>(multiViewTargets.Count);
                foreach (var part in multiViewTargets)
                {
                    if (!part.Visible) continue;
                    checkedPieces.Add(part.Surface);
                    TexturePaintSurface.Hit hit;
                    if (!part.Surface.RaycastWithin(into,nearest,out hit)) continue;
                    float d=Vector3.Dot(hit.Point-into.origin,into.direction);
                    nearest=d; inner=part.Surface; innerDoc=part.Document; landing=hit;
                    found=part.Renderer==sourceTarget.Renderer || (garment && PaddingGarmentRoot(part.Renderer)==garment);
                }
            }
            else found=inner.RaycastWithin(into,nearest,out landing);
            if (!found || Vector3.Dot(PaintLining.Winding(outer,dab.Hit.Face), PaintLining.Winding(inner,landing.Face)) >= -PaintLining.Facing)
                return null;
            var blockers=multi?multiBlockers:singleBlockers;
            var localBlockers = new List<MultiBlocker>();
            float reach = dab.Radius * 1.42f + maximum;
            foreach (var blocker in blockers)
                if (blocker.Renderer && blocker.Renderer.enabled && blocker.Renderer.gameObject.activeInHierarchy &&
                    blocker.Bounds.SqrDistance(dab.Hit.Point) <= reach * reach) localBlockers.Add(blocker);
            Func<Ray,float,bool> gap = delegate(Ray ray,float limit)
            {
                foreach(var blocker in localBlockers)
                {
                    float entry;
                    if (blocker.Bounds.Contains(ray.origin) || (blocker.Bounds.IntersectRay(ray,out entry) && entry <= limit))
                        if (blocker.BlocksRay(ray,limit,true)) return true;
                }
                return false;
            };
            if (localBlockers.Count != 0 && gap(into,Vector3.Distance(landing.Point,into.origin)-PaintLining.RayBias)) return null;
            if (dab.LiningOnly)
            {
                liningFound = true;
                Vector2 coord = Vector2.Scale(landing.UV,inner.Scale)+inner.Offset;
                if (inner.Repeat) { coord.x -= Mathf.Floor(coord.x); coord.y -= Mathf.Floor(coord.y); }
                int x = Mathf.Clamp(Mathf.FloorToInt(coord.x * innerDoc.Width),0,innerDoc.Width-1);
                int y = Mathf.Clamp(Mathf.FloorToInt(coord.y * innerDoc.Height),0,innerDoc.Height-1);
                // Warn at the pointer. The stroke mask still accepts any unshared
                // pixels around the edge of a large brush or shape.
                LiningPixelAllowed(innerDoc,y * innerDoc.Width + x);
            }
            var pair=new PaintLining { Outer=outer,Inner=inner,Document=innerDoc,Outward=outward,Hit=landing,
                Eye=dab.View,Checked=checkedPieces,GapBlocked=localBlockers.Count == 0 ? null : gap,
                SignedMaximum=Vector3.Dot(PaintLining.Winding(outer,dab.Hit.Face),outward)>=0?maximum:-maximum };
            pair.ShellBlocked=multi ? (TexturePaintSurface.TexelBlocked)new DabOcclusion(this,outer,dab,
                dab.Radius*1.42f+maximum,null,0).Blocks : SingleTexelBlocker(dab,brushShape);
            return pair;
        }

        private PaintSample LiningSample(PaintSample outer, PaintLining pair)
        {
            outer.OwnerSurface=pair.Inner;
            outer.Hit=pair.Hit; outer.Lining=pair;
            return outer;
        }
    }
}
