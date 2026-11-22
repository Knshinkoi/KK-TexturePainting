using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private readonly List<TextureUvMirror.Pair> uvMirrorPairs = new List<TextureUvMirror.Pair>();
        private readonly HashSet<int> uvMirrorPool = new HashSet<int>();
        private bool uvPickPair; private int uvPairFirst = -1; private string uvPairNote = "Select islands, then Find symmetry.";
        private void DrawUvSymmetryOptions(UiTheme theme)
        {
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent("Find symmetry", "Select the island or islands on both sides first. Use only islands containing selected vertices. Center the enabled mirror axes and highlight confident matches. Orange vertices could not be paired.")))
                FindUvSymmetry(true);
            if (GUILayout.Button(new GUIContent(uvPickPair ? "Cancel pair picking" : "Pick matching pair", "Click two matching vertices to place the enabled mirror axes halfway between them. With both axes on, pick diagonal counterparts. Your chosen pair is linked, and other confident matches are found automatically.")))
            {
                uvPickPair = !uvPickPair;
                uvPairFirst = -1;
                moveMirrorLines = false;
            }
            GUILayout.EndHorizontal();
            GUILayout.Label(uvPairNote, theme.MeshDetail);
        }
        private void FindUvSymmetry(bool center)
        {
            uvMirrorPairs.Clear();
            uvMirrorPool.Clear();
            if (uvPositions == null || uvIslands == null || uvSelected.Count == 0)
            {
                uvPairNote = "Select the islands to pair first.";
                return;
            }
            var islands = new HashSet<int>();
            foreach (int id in uvSelected)
                islands.Add(uvIslands.IslandOf[id]);
            foreach (int island in islands)
                foreach (int id in uvIslands.Vertices[island])
                    uvMirrorPool.Add(id);
            Vector2 lo = new Vector2(float.MaxValue, float.MaxValue), hi = new Vector2(float.MinValue, float.MinValue);
            foreach (int id in uvMirrorPool)
            {
                var p = Vector2.Scale((uvSpreadPositions ?? uvDragPositions ?? uvPositions)[id], uvScale) + uvOffset;
                lo = Vector2.Min(lo, p);
                hi = Vector2.Max(hi, p);
            }
            if (center)
            {
                if (document.UvMirrorX)
                    document.UvMirrorU = Mathf.Clamp01((lo.x + hi.x) / 2);
                if (document.UvMirrorY)
                    document.UvMirrorV = Mathf.Clamp01((lo.y + hi.y) / 2);
                document.Modified = true;
            }
            float tolerance = Mathf.Max(2f / Mathf.Max(document.Width, document.Height), (hi - lo).magnitude * .015f);
            int axes = (document.UvMirrorX ? 1 : 0) | (document.UvMirrorY ? 2 : 0);
            uvMirrorPairs.AddRange(TextureUvMirror.Find(uvPositions, uvMirrorPool, uvScale, uvOffset, new Vector2(document.UvMirrorU, document.UvMirrorV), axes, tolerance));
            UpdateUvPairNote();
        }
        private void UpdateUvPairNote()
        {
            var matched = new HashSet<int>();
            foreach (var pair in uvMirrorPairs)
            {
                matched.Add(pair.A);
                matched.Add(pair.B);
            }
            uvPairNote = matched.Count + " matched vertices · " + (uvMirrorPool.Count - matched.Count) + " unmatched. Matches stay linked until you search or move the lines.";
        }
        private bool PickUvSymmetryPair(Rect viewport, Rect image, Event e)
        {
            if (!uvMirrorEnabled || !uvPickPair || e.type != EventType.MouseDown || e.button != 0 || !viewport.Contains(e.mousePosition))
                return false;
            int id = PickUvVertex(e.mousePosition, image, uvOverlaps);
            if (id >= 0)
            {
                if (uvPairFirst < 0)
                {
                    uvPairFirst = id;
                    uvPairNote = "Now click its matching vertex.";
                }
                else
                {
                    var a = Vector2.Scale(uvPositions[uvPairFirst], uvScale) + uvOffset;
                    var b = Vector2.Scale((uvSpreadPositions ?? uvDragPositions ?? uvPositions)[id], uvScale) + uvOffset;
                    if (document.UvMirrorX)
                        document.UvMirrorU = Mathf.Clamp01((a.x + b.x) / 2);
                    if (document.UvMirrorY)
                        document.UvMirrorV = Mathf.Clamp01((a.y + b.y) / 2);
                    document.Modified = true;
                    uvSelected.Add(uvPairFirst);
                    uvSelected.Add(id);
                    FindUvSymmetry(false);
                    int mask = (document.UvMirrorX ? 1 : 0) | (document.UvMirrorY ? 2 : 0);
                    uvMirrorPairs.RemoveAll(pair => pair.Mask == mask && (pair.A == uvPairFirst || pair.B == uvPairFirst || pair.A == id || pair.B == id));
                    uvMirrorPairs.Add(new TextureUvMirror.Pair { A = uvPairFirst, B = id, Mask = mask });
                    UpdateUvPairNote();
                    uvPickPair = false;
                    uvPairFirst = -1;
                }
            }
            e.Use();
            return true;
        }
        private void MirrorUvTransform(Vector2[] next)
        {
            if (!uvMirrorEnabled || next == null)
                return;
            TextureUvMirror.Apply(uvPositions, next, uvSelected, uvClicked, uvMirrorPairs);
        }
        private void DrawUvSymmetryMatches(Rect viewport, Rect image)
        {
            if (!uvMirrorEnabled || uvPositions == null || Event.current.type != EventType.Repaint)
                return;
            var matched = new HashSet<int>();
            foreach (var p in uvMirrorPairs)
            {
                matched.Add(p.A);
                matched.Add(p.B);
            }
            GUI.BeginGroup(viewport);
            foreach (int id in uvMirrorPool)
            {
                if (id >= uvPositions.Length)
                    continue;
                var p = UvScreenPoint(Vector2.Scale((uvSpreadPositions ?? uvDragPositions ?? uvPositions)[id], uvScale) + uvOffset, image) - viewport.position;
                DrawUvSquare(p, matched.Contains(id) ? new Color(.2f, 1, .6f) : ColorPreferences.Get("uv-mirror-unmatched", new Color(1, .6f, .1f)));
            }
            GUI.EndGroup();
        }
    }
}
