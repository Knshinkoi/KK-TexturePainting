using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.116): pointing at the layer stack header (the orange label, not the arrows)
    // lights the material slots that use that texture in green on the model, like the Painting
    // targets lists do. The light lasts 0.5 seconds (0.50.117), then fades out in 0.3 seconds, and comes back
    // only when the pointer leaves the label and returns. Switching stacks with an arrow lights the
    // new stack the same way. Hidden meshes never light.
    internal sealed partial class TexturePaintingPanel
    {
        internal const float StackFlashHold = .5f, StackFlashFade = .3f; // By Claude (0.50.117): 0.5 s (user request; was 1 s)
        private float stackFlashAt = -1f;
        private TexturePaintDocument stackFlashDocument;
        private bool stackHeaderOver;
        private int stackHeaderFrame = -10;

        // Strength of the light at a given age: full for the hold, then a linear fade, then off.
        internal static float StackFlashStrength(float age)
        {
            if (age < 0f || age > StackFlashHold + StackFlashFade) return 0f;
            return age <= StackFlashHold ? 1f : 1f - (age - StackFlashHold) / StackFlashFade;
        }

        // Called on Repaint with the orange label's rect (the same coordinates as the mouse).
        private void NoteStackHeaderHover(Rect label, TexturePaintDocument stack)
        {
            if (Event.current.type != EventType.Repaint) return;
            bool over = stack != null && label.Contains(Event.current.mousePosition);
            if (over && !stackHeaderOver) StartStackFlash(stack);
            stackHeaderOver = over;
            stackHeaderFrame = Time.frameCount;
        }

        private void StartStackFlash(TexturePaintDocument stack)
        {
            if (stack == null || projectHighlightUnavailable) return;
            stackFlashDocument = stack;
            stackFlashAt = Time.realtimeSinceStartup;
        }

        private static void AddFlashSlot(Dictionary<Renderer, List<int>> slots, List<Renderer> renderers, Renderer r, int slot)
        {
            List<int> list;
            if (!slots.TryGetValue(r, out list)) { slots[r] = list = new List<int>(); renderers.Add(r); }
            if (!list.Contains(slot)) list.Add(slot);
        }

        // The material slots of the flashing stack, for the plugin's green highlight.
        internal void CollectStackFlash(List<Renderer> renderers, Dictionary<Renderer, List<int>> slots, out float strength)
        {
            strength = 0f;
            // The label was not drawn lately (section closed, window hidden): the next hover counts as new.
            if (Time.frameCount - stackHeaderFrame > 2) stackHeaderOver = false;
            if (stackFlashAt < 0f) return;
            strength = StackFlashStrength(Time.realtimeSinceStartup - stackFlashAt);
            var doc = stackFlashDocument;
            if (strength <= 0f || doc == null || !active || !InProjectWork || projectHighlightUnavailable || HasPendingConfirmation || !PaintRoot)
            {
                if (strength <= 0f) { stackFlashAt = -1f; stackFlashDocument = null; }
                strength = 0f;
                return;
            }
            if (MultiMeshPainting)
            {
                foreach (var item in multiTargets)
                {
                    var r = item.Renderer;
                    if (item.Document != doc || !r || item.Property != MultiProperty || !WorkChecklistChecked(r, item.Slot)) continue;
                    if (WorkMeshVisible(r) && OwnsPaintTransform(r.transform)) AddFlashSlot(slots, renderers, r, item.Slot);
                }
            }
            else
            {
                if (doc == document && target && WorkMeshVisible(target) && OwnsPaintTransform(target.transform)) AddFlashSlot(slots, renderers, target, slot);
                // Other meshes that paint the same texture share this stack.
                foreach (var entry in documents.Values)
                {
                    var r = entry.Renderer;
                    if (entry.Document != doc || !r || !WorkMeshVisible(r) || !OwnsPaintTransform(r.transform)) continue;
                    AddFlashSlot(slots, renderers, r, entry.Slot);
                }
            }
            if (renderers.Count == 0) strength = 0f;
        }
    }
}
