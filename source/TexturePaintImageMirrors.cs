using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private bool ImageMirrorX
        {
            get
            {
                return UvEditing ? document.UvMirrorX : document.MirrorX;
            }
            set
            {
                if (UvEditing)
                    document.UvMirrorX = value;
                else
                    document.MirrorX = value;
            }
        }
        private bool ImageMirrorY
        {
            get
            {
                return UvEditing ? document.UvMirrorY : document.MirrorY;
            }
            set
            {
                if (UvEditing)
                    document.UvMirrorY = value;
                else
                    document.MirrorY = value;
            }
        }
        private float ImageMirrorU
        {
            get
            {
                return UvEditing ? document.UvMirrorU : document.MirrorU;
            }
            set
            {
                if (UvEditing)
                    document.UvMirrorU = value;
                else
                    document.MirrorU = value;
            }
        }
        private float ImageMirrorV
        {
            get
            {
                return UvEditing ? document.UvMirrorV : document.MirrorV;
            }
            set
            {
                if (UvEditing)
                    document.UvMirrorV = value;
                else
                    document.MirrorV = value;
            }
        }
        private bool MirrorPositioning
        {
            get
            {
                // By Claude (0.50.129): also while several targets are checked; 2D strokes paint only the shown texture.
                return document != null && moveMirrorLines && (!UvEditing || uvMirrorEnabled) && (ImageMirrorX || ImageMirrorY);
            }
        }
        private bool uvMirrorEnabled, moveMirrorLines;
        private GUIStyle mirrorPositionStyle;
        private int mirrorLineControl, mirrorLineAxis;
        private bool TiledPaintTarget
        {
            get
            {
                if (document == null || !target) return false;
                Material m;
                try { m = SourceMaterial(); } catch (InvalidOperationException) { return false; } // By Claude (0.43.14): also read while drawing the cursor
                if (!m || !m.HasProperty(document.Property))
                    return false;
                return ScaleTiled(m.GetTextureScale(document.Property));
            }
        }
        // By Claude (0.43.14): one red line per mesh whose material stretches the
        // painted texture (scale not 1 by 1). Single-mesh: the painted mesh.
        // Multi-mesh: every checked mesh, whatever texture the 2D view shows,
        // because 3D strokes skip those meshes (see CollectMultiBlockers).
        private void DrawTiledPaintWarning()
        {
            if (document == null)
                return;
            var c = GUI.color;
            GUI.color = new Color(1, .3f, .35f);
            try
            {
                if (!PaintAcrossCheckedMeshes)
                {
                    if (!TiledPaintTarget) return;
                    Vector2 tiledScale, tiledOffset;
                    string detail = TiledPaintDetail(out tiledScale, out tiledOffset);
                    if (detail.Length == 0)
                        GUILayout.Label(new GUIContent("Tiled texture 3D painting disabled", "This texture's scale is not 1 by 1. Edit its single image in the 2D view; changes appear wherever the material uses it. UV editing remains available."));
                    else
                        GUILayout.Label(new GUIContent(detail, TiledTooltip(tiledScale)));
                    return;
                }
                foreach (var item in multiTargets)
                {
                    if (!MultiTargetTiled(item)) continue;
                    Vector2 scale = item.Original.GetTextureScale(item.Property);
                    GUILayout.Label(new GUIContent(TiledLine(item.Renderer), TiledTooltip(scale)));
                }
            }
            finally { GUI.color = c; }
        }
        private static bool ScaleTiled(Vector2 scale)
        { return Mathf.Abs(scale.x - 1) > 1e-5f || Mathf.Abs(scale.y - 1) > 1e-5f; }
        private bool MultiTargetTiled(MultiPaintTarget item)
        {
            return item != null && item.Renderer && item.Original && item.Original.HasProperty(item.Property) &&
                ScaleTiled(item.Original.GetTextureScale(item.Property));
        }
        private static string TiledTooltip(Vector2 scale)
        {
            return "This mesh's material uses Scale " + TiledNumber(scale.x) + " \u00d7 " + TiledNumber(scale.y) +
                " for this texture, so its faces do not match the image one to one. Brush strokes on the character skip it; paint it in the 2D view. Changes appear wherever the material uses the image. Material Editor shows this number when this mesh is ticked under Renderers. This setting is read from the material.";
        }
        private string TiledLine(Renderer piece)
        {
            string owner = MeshOwnerLabel(piece);
            return "Mesh " + piece.name + (owner.Length == 0 || owner == piece.name ? "" : " (" + owner + ")") + " is not at Scale 1 \u00d7 1, 3D editing disabled";
        }
        private string MeshOwnerLabel(Renderer piece)
        {
            try
            {
                var item = WorkItemFor(piece);
                if (item != null) return item.AccessorySlot >= 0 ? PartLabel(item) : item.Name;
                var owner = ProjectOwner(piece);
                return owner == null ? "" : ProjectLabels.Display(owner.Name);
            }
            catch (Exception) { return ""; }
        }
        private string TiledPaintDetail(out Vector2 scale, out Vector2 offset)
        {
            scale = Vector2.one; offset = Vector2.zero;
            try
            {
                var m = SourceMaterial();
                if (!target || document == null || !m || !m.HasProperty(document.Property)) return "";
                scale = m.GetTextureScale(document.Property); offset = m.GetTextureOffset(document.Property);
                return TiledLine(target);
            }
            catch (Exception) { return ""; }
        }
        private static string TiledNumber(float value)
        { return value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture); }
        // By Claude (0.50.129): what the 2D mirror reaches while several targets are checked.
        internal static string MirrorScopeText(string shown, IList<string> sharers)
        {
            string text = " While several targets are checked, it mirrors your 2D strokes on " + shown + " only.";
            if (sharers != null && sharers.Count > 0)
                text += " The checked " + JoinNames(sharers) + (sharers.Count == 1 ? " uses" : " use") + " the same image and show" + (sharers.Count == 1 ? "s" : "") + " the mirrored paint too.";
            return text + " Strokes on the model use the 3D mirror plane instead.";
        }

        private void DrawImageMirrorOptions(UiTheme theme)
        {
            if (document == null)
                return;
            string reach = "";
            if (PaintAcrossCheckedMeshes) { UpdateActionScope(); reach = MirrorScopeText(scopeName, scopeSharers); }

            if (UvEditing)
            {
                uvMirrorEnabled = GUILayout.Toggle(uvMirrorEnabled, new GUIContent("Mirror UV editing", "Link matching vertices within the chosen islands. Find symmetry first. Existing differences are preserved; unmatched vertices move normally."));
                if (!uvMirrorEnabled)
                    return;
            }
            if (!UvEditing)
                GUILayout.Label(new GUIContent("2D mirror painting", "Mirror Paint, Eraser and Smear inside this image. These switches and positions are independent of UV mirroring and the 3D mirror plane." + reach), theme.MeshDetail);
            GUILayout.BeginHorizontal();
            bool x = GUILayout.Toggle(ImageMirrorX, new GUIContent("Left ↔ Right", "Mirror across a movable vertical line in the 2D image." + reach), ImageMirrorX ? theme.PendingWrappedButton : theme.WrappedButton);
            bool y = GUILayout.Toggle(ImageMirrorY, new GUIContent("Top ↕ Bottom", "Mirror across a movable horizontal line. Enable both axes for four-way mirroring." + reach), ImageMirrorY ? theme.PendingWrappedButton : theme.WrappedButton);
            if (x != ImageMirrorX || y != ImageMirrorY)
            {
                ImageMirrorX = x;
                ImageMirrorY = y;
                document.Modified = true;
                uvMirrorPairs.Clear();
            }
            GUILayout.EndHorizontal();
            if (!x && !y)
                return;
            GUILayout.BeginHorizontal();
            if (mirrorPositionStyle == null) mirrorPositionStyle = new GUIStyle(GUI.skin.toggle) { richText = true };
            moveMirrorLines = GUILayout.Toggle(moveMirrorLines, new GUIContent("Position mirror lines" + (moveMirrorLines ? " <color=#FF5555>(2D painting OFF)</color>" : ""), "Drag the lines in the image. 2D painting is off while positioning them. The arrows beside the pointer mean move the mirror; the crossed-out brush means painting is off. Turn this off to paint or edit vertices. Changing a line clears UV pairing."), mirrorPositionStyle);
            if (GUILayout.Button(new GUIContent("Reset mirror positions", "Center both mirror lines in this image. Paint and UV positions stay unchanged.")))
            {
                ImageMirrorU = ImageMirrorV = .5f;
                document.Modified = true;
                uvMirrorPairs.Clear();
            }
            GUILayout.EndHorizontal();
            if (!UvEditing)
            {
                bool value = GUILayout.Toggle(document.TrueMirror, new GUIContent("True mirror", "Reflect brush artwork as well as its position. Turn off to keep lettering and image brushes facing the same way. Smear movement is always reflected."));
                if (value != document.TrueMirror)
                {
                    document.TrueMirror = value;
                    document.Modified = true;
                }
            }
            else
                DrawUvSymmetryOptions(theme);
        }
        private void HandleImageMirrorLines(Rect viewport, Rect image, Event e)
        {
            if (document == null || !moveMirrorLines || UvEditing && !uvMirrorEnabled || !GUI.enabled || Busy || gesture)
                return;
            int id = GUIUtility.GetControlID(0x43464d49, FocusType.Passive);
            if (e.type == EventType.MouseDown && e.button == 0 && viewport.Contains(e.mousePosition) && GUIUtility.hotControl == 0)
            {
                float dx = Mathf.Abs(e.mousePosition.x - (image.x + image.width * ImageMirrorU));
                float dy = Mathf.Abs(e.mousePosition.y - (image.yMax - image.height * ImageMirrorV));
                if (ImageMirrorX && dx < 8 || ImageMirrorY && dy < 8)
                {
                    mirrorLineAxis = ImageMirrorX && dx < 8 ? 0 : 1;
                    mirrorLineControl = id;
                    GUIUtility.hotControl = id;
                    e.Use();
                }
            }
            if (mirrorLineControl == id && GUIUtility.hotControl == id && (e.type == EventType.MouseDrag || e.rawType == EventType.MouseUp))
            {
                var uv = InspectionUv(e.mousePosition, image);
                if (mirrorLineAxis == 0)
                    ImageMirrorU = Mathf.Clamp01(uv.x);
                else
                    ImageMirrorV = Mathf.Clamp01(uv.y);
                document.Modified = true;
                uvMirrorPairs.Clear();
                if (e.rawType == EventType.MouseUp)
                {
                    GUIUtility.hotControl = 0;
                    mirrorLineControl = 0;
                }
                e.Use();
            }
        }
        private void DrawImageMirrorLines(Rect viewport, Rect image)
        {
            if (document == null || UvEditing && !uvMirrorEnabled || Event.current.type != EventType.Repaint)
                return;
            GUI.BeginGroup(viewport);
            var c = ColorPreferences.Get("image-mirror-lines", new Color(.2f, .8f, 1f, .8f));
            float x = image.x + image.width * ImageMirrorU - viewport.x, y = image.yMax - image.height * ImageMirrorV - viewport.y;
            // By Claude (0.43.35): plain upright rectangles. A rotated line strip as
            // long as a tall view was clipped by the view before it was rotated, so
            // part of the vertical mirror line vanished when the 2D view was enlarged.
            Color previous = GUI.color; GUI.color = c;
            try
            {
                if (ImageMirrorX)
                    GUI.DrawTexture(new Rect(x - .5f, 0, 1, viewport.height), Texture2D.whiteTexture);
                if (ImageMirrorY)
                    GUI.DrawTexture(new Rect(0, y - .5f, viewport.width, 1), Texture2D.whiteTexture);
            }
            finally { GUI.color = previous; }
            GUI.EndGroup();
        }
        private void AppendImageMirrors(List<PaintSample> samples, PaintSample original, bool drawingShape = false)
        {
            if (document == null) // By Claude (0.50.129): 2D strokes in multi-mesh painting reach only the shown texture
                return;
            float aspect = document.Width / (float)document.Height;
            int first = Math.Max(0, samples.Count - 1);
            for (int mask = 1; mask < 4; mask++)
            {
                if ((mask & 1) != 0 && !document.MirrorX || (mask & 2) != 0 && !document.MirrorY)
                    continue;
                var m = original;
                var p = m.Hit.Point;
                if ((mask & 1) != 0)
                {
                    p.x = 2 * document.MirrorU * aspect - p.x;
                    m.Delta.x = -m.Delta.x;
                    if (drawingShape || document.TrueMirror)
                    {
                        m.Right.x = -m.Right.x;
                        m.Up.x = -m.Up.x;
                    }
                }
                if ((mask & 2) != 0)
                {
                    p.y = 2 * document.MirrorV - p.y;
                    m.Delta.y = -m.Delta.y;
                    if (drawingShape || document.TrueMirror)
                    {
                        m.Right.y = -m.Right.y;
                        m.Up.y = -m.Up.y;
                    }
                }
                if (p.x < 0 || p.x > aspect || p.y < 0 || p.y > 1)
                    continue;
                bool duplicate = false;
                for (int j = first; j < samples.Count; j++)
                    if ((samples[j].Hit.Point - p).sqrMagnitude < 1e-12f)
                    {
                        duplicate = true;
                        break;
                    }
                if (!duplicate || drawingShape)
                {
                    m.Hit.Point = p;
                    samples.Add(m);
                }
            }
        }
    }
}
