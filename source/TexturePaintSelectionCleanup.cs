using System;
using System.Collections.Generic;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.77): Grow, Shrink and Fill holes for the pixel selection (Brush
    // selection and Select by color share it). Pure math on a w x h mask (255 = selected).
    internal static class SelectionCleanup
    {
        // Distance (in pixels x 3, chamfer 3-4, close to round) from each pixel to the
        // nearest pixel whose selected state equals target; capped.
        private static ushort[] Distance(byte[] mask, int w, int h, bool target, int cap)
        {
            var d = new ushort[w * h];
            ushort far = (ushort)Math.Min(65000, cap * 3 + 8);
            for (int i = 0; i < d.Length; i++) d[i] = (mask[i] != 0) == target ? (ushort)0 : far;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int p = y * w + x; int v = d[p]; if (v == 0) continue;
                    if (x > 0) v = Math.Min(v, d[p - 1] + 3);
                    if (y > 0) { v = Math.Min(v, d[p - w] + 3); if (x > 0) v = Math.Min(v, d[p - w - 1] + 4); if (x + 1 < w) v = Math.Min(v, d[p - w + 1] + 4); }
                    d[p] = (ushort)Math.Min(v, far);
                }
            for (int y = h - 1; y >= 0; y--)
                for (int x = w - 1; x >= 0; x--)
                {
                    int p = y * w + x; int v = d[p]; if (v == 0) continue;
                    if (x + 1 < w) v = Math.Min(v, d[p + 1] + 3);
                    if (y + 1 < h) { v = Math.Min(v, d[p + w] + 3); if (x + 1 < w) v = Math.Min(v, d[p + w + 1] + 4); if (x > 0) v = Math.Min(v, d[p + w - 1] + 4); }
                    d[p] = (ushort)Math.Min(v, far);
                }
            return d;
        }

        // Every pixel within pixels of the selection becomes selected.
        internal static byte[] Grow(byte[] mask, int w, int h, int pixels)
        {
            ushort[] d = Distance(mask, w, h, true, pixels);
            var result = new byte[mask.Length];
            for (int i = 0; i < result.Length; i++) result[i] = d[i] <= pixels * 3 ? (byte)255 : (byte)0;
            return result;
        }

        // Every selected pixel within pixels of an unselected one is deselected.
        internal static byte[] Shrink(byte[] mask, int w, int h, int pixels)
        {
            ushort[] d = Distance(mask, w, h, false, pixels);
            var result = new byte[mask.Length];
            for (int i = 0; i < result.Length; i++) result[i] = mask[i] != 0 && d[i] > pixels * 3 ? (byte)255 : (byte)0;
            return result;
        }

        // Unselected areas completely surrounded by the selection (not reaching the texture's
        // edge) become selected: inner lines, slots and dots of a decal.
        internal static byte[] FillHoles(byte[] mask, int w, int h)
        {
            var outside = new byte[mask.Length];
            var queue = new Queue<int>();
            Action<int> start = delegate(int p) { if (mask[p] == 0 && outside[p] == 0) { outside[p] = 1; queue.Enqueue(p); } };
            for (int x = 0; x < w; x++) { start(x); start((h - 1) * w + x); }
            for (int y = 0; y < h; y++) { start(y * w); start(y * w + w - 1); }
            while (queue.Count > 0)
            {
                int p = queue.Dequeue(), x = p % w;
                if (x > 0) start(p - 1);
                if (x + 1 < w) start(p + 1);
                if (p >= w) start(p - w);
                if (p + w < mask.Length) start(p + w);
            }
            var result = new byte[mask.Length];
            for (int i = 0; i < result.Length; i++) result[i] = mask[i] != 0 || outside[i] == 0 ? (byte)255 : (byte)0;
            return result;
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private float selectionCleanupPixels = 2f;

        // Under the selection method's controls while there is a pixel selection.
        private void DrawSelectionCleanup(UiTheme theme)
        {
            if (document == null || document.ColorSelectionMask == null) return;
            bool before = GUI.enabled;
            GUI.enabled = before && !Busy && !gesture && !colorSelectionPending;
            GUILayout.BeginHorizontal();
            int n = Mathf.RoundToInt(selectionCleanupPixels);
            if (GUILayout.Button(new GUIContent("Grow", "Make the selected area " + n + " px bigger all around, for example to take in a decal's dark outline. Undo is available.")))
                Attempt(delegate { ApplySelectionCleanup(0); });
            if (GUILayout.Button(new GUIContent("Shrink", "Make the selected area " + n + " px smaller all around, for example to drop a thin line of background. Undo is available.")))
                Attempt(delegate { ApplySelectionCleanup(1); });
            if (GUILayout.Button(new GUIContent("Fill holes", "Select every gap that the selection completely surrounds: inner lines, slots and dots inside a decal. Undo is available.")))
                Attempt(delegate { ApplySelectionCleanup(2); });
            GUILayout.EndHorizontal();
            GUI.enabled = before;
            selectionCleanupPixels = Mathf.Round(PaintSlider("Grow / Shrink by", selectionCleanupPixels, 1, 32, " px", "How many texture pixels Grow and Shrink add or remove around the selected area.", theme, false));
        }

        private void ApplySelectionCleanup(int operation)
        {
            if (document == null || document.ColorSelectionMask == null || Busy || gesture) return;
            int w = document.Width, h = document.Height, n = Mathf.RoundToInt(selectionCleanupPixels);
            EnsureWorkspaceGrowth((long)w * h * (operation == 2 ? 6 : 3));
            byte[] old = document.ColorSelectionMask;
            byte[] next = operation == 0 ? SelectionCleanup.Grow(old, w, h, n) : operation == 1 ? SelectionCleanup.Shrink(old, w, h, n) : SelectionCleanup.FillHoles(old, w, h);
            BeginSelectionRecord(); // one Undo step (selection history)
            bool byBrush = document.SelectionByBrush, byColor = document.SelectionByColor;
            int before = document.ColorSelectionCount;
            document.SetColorSelection(next);
            document.SelectionByBrush = byBrush; document.SelectionByColor = byColor;
            linkedSelectionSource = null; linkedSelectionDocument = null;
            colorSourcePixels = colorPreviousMask = null; colorSelectionPending = false; // tolerance no longer re-runs the last click
            colorDisplayDirty = true; colorDisplayRefreshAt = 0;
            int after = document.ColorSelectionCount;
            Message((operation == 0 ? "Grew" : operation == 1 ? "Shrank" : "Filled holes in") + " the selected area: " + before.ToString("N0") + " → " + after.ToString("N0") + " texture pixels.");
        }
    }
}
