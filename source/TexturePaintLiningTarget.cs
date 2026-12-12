using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private bool liningNotice, liningFound, liningNoPair;
        private int liningWitness;

        // Test the whole garment, never just the face under the cursor. An unlined
        // sleeve on a lined jacket must not turn a running stroke into an outer stroke.
        private bool PrepareLining(bool multi)
        {
            liningNotice = liningFound = false;
            if (!LiningPreferences.Enabled) return false;
            float reach = LiningPreferences.Millimeters * .001f;
            if (multi)
            {
                if (multiViewTargets == null || multiViewTargets.Count == 0) return true;
                foreach (var part in multiViewTargets)
                {
                    if (!part.Visible || part.Surface == null || part.Surface.Surface == null) continue;
                    if (HasLining(part.Surface, part.Surface, reach)) return LiningReady();
                    var root = PaddingGarmentRoot(part.Renderer);
                    foreach (var candidate in multiViewTargets)
                    {
                        if (candidate == part || !candidate.Visible || candidate.Surface == null ||
                            candidate.Surface.Surface == null) continue;
                        if (part.Renderer != candidate.Renderer && (!root || PaddingGarmentRoot(candidate.Renderer) != root)) continue;
                        if (HasLining(part.Surface, candidate.Surface, reach)) return LiningReady();
                    }
                }
            }
            else
            {
                if (surface == null || surface.Surface == null) return true;
                if (HasLining(surface, surface, reach)) return LiningReady();
            }
            liningNoPair = true;
            liningGuards = null;
            LiningPreferences.Mode = LiningMode.Outer;
            ShowLayerToast("Garment has no lining", "Switched to Outer only · None found within " +
                LiningPreferences.Millimeters.ToString("0.#") + " mm");
            return false;
        }

        private bool LiningReady()
        {
            liningNoPair = false;
            return true;
        }

        private bool HasLining(TexturePaintSurface outside, TexturePaintSurface inside, float reach)
        {
            if (outside != inside)
            {
                var bounds = outside.Bounds;
                bounds.Expand(2f * reach);
                if (!bounds.Intersects(inside.Bounds)) return false;
            }
            // Retest the previous successful triangle first, even after a pose
            // change. Use raw geometry so masks and selections cannot switch modes.
            var mesh = outside.Surface;
            int count = mesh.FaceCount;
            for (int i = 0; i < count; ++i)
            {
                int face = (liningWitness + i) % count;
                Vector3 a,b,c;
                mesh.GetWorldTriangle(face, out a, out b, out c);
                var normal = TexturePaintGeometryNormals.Unit(Vector3.Cross(b-a,c-a));
                if (normal.sqrMagnitude < .5f) continue;
                var point = (a+b+c) / 3f;
                for (int side = 0; side < 2; ++side)
                {
                    Vector3 direction = side == 0 ? -normal : normal;
                    BrushSurface.Hit hit;
                    if (!inside.Surface.Raycast(new Ray(point + direction * PaintLining.RayBias, direction),
                        reach, null, null, out hit)) continue;
                    if (Vector3.Dot(normal, PaintLining.Winding(inside, hit.Face)) >= -PaintLining.Facing) continue;
                    liningWitness = face;
                    return true;
                }
            }
            return false;
        }

        private void NoteLiningMiss()
        {
            if (liningNotice || liningFound) return;
            liningNotice = true;
            ShowLayerToast("No lining here", "Try another part of the garment or increase the lining distance.");
        }

        private void NoteSharedLining()
        {
            if (liningNotice) return;
            liningNotice = true;
            ShowLayerToast("Shared texture pixels", "The lining and outside share these pixels. They are protected.");
        }

        // CPU, GPU and guided tools all read the same per-stroke pixel selection.
        // Build it once per UV layout, keeping the user's own selection separate.
        private sealed class LiningGuard
        {
            internal long Layout;
            internal bool[] Blocked;
            internal byte[] Allowed;
            internal int Revision;
            internal WeakReference Selection;
        }
        private Dictionary<TexturePaintDocument,LiningGuard> liningGuards;

        private void ApplyLiningProtection(bool multi)
        {
            var next = new Dictionary<TexturePaintDocument,LiningGuard>();
            var documents = new Dictionary<TexturePaintDocument,List<TexturePaintSurface>>();
            if (multi)
            {
                foreach (var t in multiViewTargets)
                {
                    if (!t.Visible || t.Document == null || t.Surface == null) continue;
                    List<TexturePaintSurface> parts;
                    if (!documents.TryGetValue(t.Document, out parts))
                        documents.Add(t.Document, parts = new List<TexturePaintSurface>());
                    if (!parts.Contains(t.Surface)) parts.Add(t.Surface);
                }
            }
            else
            {
                documents.Add(document, new List<TexturePaintSurface> { surface });
                if (document.Companion != null && companionSurface != null && paintOvertex1)
                    documents.Add(document.Companion, new List<TexturePaintSurface> { companionSurface });
            }
            foreach (var item in documents)
            {
                var guard = BuildLiningGuard(item.Key, item.Value);
                next.Add(item.Key,guard);
            }
            liningGuards = next;
            foreach (var item in next)
                if (item.Value.Blocked != null) item.Key.CanvasStrokeMask = item.Value.Allowed;
        }

        private bool[] LiningProtectedPixels(TexturePaintDocument doc, List<TexturePaintSurface> parts)
        {
            return BuildLiningGuard(doc,parts).Blocked;
        }

        private bool[] LiningProtectedPixels(TexturePaintDocument doc)
        {
            LiningGuard guard;
            if (liningGuards != null && liningGuards.TryGetValue(doc,out guard)) return guard.Blocked;
            return null;
        }

        private bool LiningPixelAllowed(TexturePaintDocument doc,int pixel)
        {
            bool[] blocked = LiningProtectedPixels(doc);
            if (blocked == null || !blocked[pixel]) return true;
            NoteSharedLining();
            return false;
        }

        private LiningGuard BuildLiningGuard(TexturePaintDocument doc,List<TexturePaintSurface> parts)
        {
            int w = doc.Width, h = doc.Height, size = checked(w*h);
            long layout = 17;
            var options = new TexturePaintSeamOptions();
            foreach (var part in parts)
                layout = unchecked(layout * 397 + TexturePaintGpuSeams.Fingerprint(part,null,w,h,options));
            LiningGuard guard;
            if (liningGuards == null || !liningGuards.TryGetValue(doc,out guard) || guard.Layout != layout)
            {
                guard = new LiningGuard { Layout = layout };
                var seen = new bool[size];
                long work = 0;
                foreach (var part in parts)
                {
                    var indices = part.Triangles;
                    for (int i=0; i<indices.Length; i+=3)
                    {
                        Vector2 a = Vector2.Scale(part.UV[indices[i]],part.Scale)+part.Offset;
                        Vector2 b = Vector2.Scale(part.UV[indices[i+1]],part.Scale)+part.Offset;
                        Vector2 c = Vector2.Scale(part.UV[indices[i+2]],part.Scale)+part.Offset;
                        TexturePaintGpuSeams.FindSharedPixels(seen,ref guard.Blocked,w,h,a.x,a.y,b.x,b.y,c.x,c.y,part.Repeat,ref work);
                    }
                }
            }
            if (guard.Blocked == null) return guard;
            byte[] selection = doc.HasColorRestriction ? doc.ColorSelectionMask : null;
            if (guard.Allowed == null || guard.Revision != doc.SelectionRevision ||
                (selection == null ? guard.Selection != null : guard.Selection == null || guard.Selection.Target != selection))
            {
                var mask = new byte[size];
                for (int i=0; i<size; i++)
                    if (!guard.Blocked[i]) mask[i] = selection == null ? (byte)255 : selection[i];
                guard.Revision = doc.SelectionRevision;
                guard.Selection = selection == null ? null : new WeakReference(selection);
                guard.Allowed = mask;
            }
            return guard;
        }
    }

    internal static partial class TexturePaintGpuSeams
    {
        // Half-open scanlines give adjoining triangles a single owner along a
        // shared edge. Stacked islands and repeated tiles get two or more owners.
        internal static void FindSharedPixels(bool[] seen,ref bool[] shared,int w,int h,
            double ax,double ay,double bx,double by,double cx,double cy,bool repeat,ref long work)
        {
            CheckCoordinates(ax,ay,bx,by,cx,cy);
            ax*=w; bx*=w; cx*=w; ay*=h; by*=h; cy*=h;
            if (ay>by) SwapLiningPoint(ref ax,ref ay,ref bx,ref by);
            if (by>cy) SwapLiningPoint(ref bx,ref by,ref cx,ref cy);
            if (ay>by) SwapLiningPoint(ref ax,ref ay,ref bx,ref by);
            int start=(int)Math.Ceiling(ay-.5), end=(int)Math.Ceiling(cy-.5);
            if (!repeat) { start=Math.Max(0,start); end=Math.Min(h,end); }
            if (start>=end) return;
            ChargeRasterWork((long)(end-start)*16,ref work);
            for (int row=start; row<end; row++)
            {
                double y=row+.5;
                double u=ax+(cx-ax)*((y-ay)/(cy-ay));
                double v=y<by ? ax+(bx-ax)*((y-ay)/(by-ay)) : bx+(cx-bx)*((y-by)/(cy-by));
                int left=(int)Math.Ceiling(Math.Min(u,v)-.5-1e-8), right=(int)Math.Ceiling(Math.Max(u,v)-.5-1e-8);
                if(!repeat){ left=Math.Max(0,left); right=Math.Min(w,right); }
                if(left>=right) continue;
                int length=Math.Min(right-left,2*w);
                ChargeRasterWork((length+7)/8,ref work);
                int line=(repeat ? Modulo(row,h) : row)*w;
                int x=repeat ? Modulo(left,w) : left;
                for(int j=0;j<length;j++)
                {
                    int k=line+x;
                    if(seen[k])
                    {
                        if(shared==null) shared=new bool[seen.Length];
                        shared[k]=true;
                    }
                    seen[k]=true;
                    if(++x==w) x=0;
                }
            }
        }

        private static void SwapLiningPoint(ref double x,ref double y,ref double u,ref double v)
        {
            double temp=x; x=u; u=temp;
            temp=y; y=v; v=temp;
        }
    }
}
