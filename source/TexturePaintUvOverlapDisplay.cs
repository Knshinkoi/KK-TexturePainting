using System;
using System.Threading;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private bool uvShowOverlaps;
        private static readonly Color UvOverlapColor = new Color(1f, .22f, .55f, .64f);
        private static readonly GUIContent UvOverlapOption = new GUIContent("Show UV overlaps",
            "Select an island. Pink marks the texture area it shares with other islands in this editor and the matching patches on those pieces in 3D.");

        private static readonly GUIContent UvOverlapNeedsIslands = new GUIContent(UvOverlapOption.text,
            "Select Islands in the UV editor to show UV overlaps.");

        private sealed class UvOverlapCheck
        {
            internal Vector2[] Positions;
            internal int[][] Faces;
            internal int Island;
            internal Vector2 Scale, Offset;
            internal bool Repeat;
            internal volatile bool Cancelled, Done;
            internal TexturePaintUvOverlaps.Result Result;
            internal string Error;
        }

        private UvOverlapCheck uvOverlapCheck;
        private int uvOverlapRunning;

        private void ClearUvOverlapCheck()
        {
            if (uvOverlapCheck == null) return;
            uvOverlapCheck.Cancelled = true;
            uvOverlapCheck = null;
            uvDrawnOverlaps = null;
            uvOverlayDirty = true;
            ClearUvOverlapTints();
        }

        private TexturePaintUvOverlaps.Result CurrentUvOverlaps()
        {
            if (!uvShowOverlaps || !uvEditActive || !uvPickIsland || uvIsland < 0 || uvSelected.Count == 0 ||
                uvDragPositions != null || UvSpreadActive || uvIslands == null || uvIsland >= uvIslands.Faces.Length)
            {
                ClearUvOverlapCheck();
                return null;
            }
            var check = uvOverlapCheck;
            if (check != null && check.Positions == uvPositions && check.Faces == uvIslands.Faces &&
                check.Island == uvIsland && check.Scale.Equals(uvScale) && check.Offset.Equals(uvOffset) && check.Repeat == uvRepeat)
                return check.Done ? check.Result : null;

            ClearUvOverlapCheck();
            // The previous request may still be leaving the pool. The next frame
            // will schedule the latest selection without queuing obsolete layouts.
            if (Interlocked.CompareExchange(ref uvOverlapRunning, 1, 0) != 0) return null;
            check = new UvOverlapCheck { Positions = uvPositions, Faces = uvIslands.Faces, Island = uvIsland,
                Scale = uvScale, Offset = uvOffset, Repeat = uvRepeat };
            uvOverlapCheck = check;
            try
            {
                if (!ThreadPool.QueueUserWorkItem(RunUvOverlapCheck, check))
                    throw new InvalidOperationException("The overlap check could not start.");
            }
            catch (Exception ex)
            {
                check.Error = ex.Message;
                check.Done = true;
                Interlocked.Exchange(ref uvOverlapRunning, 0);
            }
            return null;
        }

        private void RunUvOverlapCheck(object state)
        {
            var check = (UvOverlapCheck)state;
            try
            {
                // Commits replace the coordinate array. Drag previews use their
                // own array. This worker reads the committed layout without Unity objects.
                check.Result = TexturePaintUvOverlaps.Build(check.Positions, check.Faces, check.Island,
                    check.Scale, check.Offset, check.Repeat, delegate { return check.Cancelled; });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { check.Error = ex.Message; }
            finally
            {
                check.Done = true;
                Interlocked.Exchange(ref uvOverlapRunning, 0);
            }
        }

        private string UvOverlapStatus()
        {
            var result = CurrentUvOverlaps();
            if (uvSelected.Count == 0 || uvIsland < 0) return "Select an island to check for overlaps.";
            if (uvDragPositions != null || UvSpreadActive) return "Overlaps update after the UV edit.";
            if (uvOverlapCheck != null && uvOverlapCheck.Done && uvOverlapCheck.Error != null)
                return "Overlap check unavailable. " + uvOverlapCheck.Error;
            if (result == null) return "Checking for overlaps…";
            int count = result.OtherIslands.Length;
            if (count == 0) return "No overlap with other islands in this layout.";
            return count == 1 ? "Pink marks shared space with 1 other island." :
                "Pink marks shared space with " + count + " other islands.";
        }

        private static void DrawUvOverlapFill(Rect view, TexturePaintUvOverlaps.Result result)
        {
            if (result == null || result.Triangles.Count == 0) return;
            GL.Begin(GL.TRIANGLES);
            try
            {
                GL.Color(UvOverlapColor);
                foreach (var patch in result.Triangles)
                {
                    DrawUvOverlapVertex(patch.A.UV, view);
                    DrawUvOverlapVertex(patch.B.UV, view);
                    DrawUvOverlapVertex(patch.C.UV, view);
                }
            }
            finally { GL.End(); }
        }

        private static void DrawUvOverlapVertex(Vector2 uv, Rect view)
        {
            GL.Vertex3((uv.x - view.x) / view.width, (uv.y - view.y) / view.height, 0f);
        }
    }
}
