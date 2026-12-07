using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.123): Copy texture to moved UVs can be undone. The copy is one Undo step over
    // every texture it went to. In the UV editor it is a step of the UV history: the first Ctrl+Z
    // removes the copied texture (the island stays moved and can be copied again), the next undoes the
    // move. The history is kept through the editor closing and reopening around the copy. After the
    // editor is closed, a normal Ctrl+Z removes the copy from all those textures together.
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class UvCopyStep
        {
            internal Vector2[] FromBefore, FromAfter;
            internal TexturePaintDocument TokenOwner;
            internal object Token;
        }

        private List<object> uvUndoStash;
        private bool uvStashPickIsland;
        private UvCopyStep uvCopyStepPending;
        private Renderer uvStashRenderer; private int uvStashSlot = -1, uvStashChannel = -1;

        private void StashUvHistory()
        {
            uvStashPickIsland=uvPickIsland;
            if(uvPickIsland && uvIsland>=0 && uvIsland<uvIslands.Vertices.Length && uvIslands.Vertices[uvIsland].Length>0)
            {
                int vertex=uvIslands.Vertices[uvIsland][0];
                var part=uvParts.Find(p=>vertex>=p.Offset && vertex<p.Offset+p.Count);
                if(part!=null) { uvRoomRestoreOwner=part.Renderer; uvRoomRestoreVertex=vertex-part.Offset; }
            }
            uvUndoStash = new List<object>(uvUndo);
            uvStashRenderer = uvEditRenderer; uvStashSlot = uvEditSlot; uvStashChannel = uvEditChannel;
        }

        // After the editor reopens on the same mesh: the earlier history, then the copy on top.
        private void RestoreUvHistoryAfterCopy()
        {
            var stash = uvUndoStash; var step = uvCopyStepPending;
            uvUndoStash = null; uvCopyStepPending = null;
            if (!uvEditActive || uvEditRenderer != uvStashRenderer || uvEditSlot != uvStashSlot || uvEditChannel != uvStashChannel)
            { DropUvHistoryStash(); return; }
            uvUndo.Clear(); uvRedo.Clear();
            if (stash != null) uvUndo.AddRange(stash);
            uvPickIsland=uvStashPickIsland;
            if (uvRoomRestoreRedo != null) { uvRedo.AddRange(uvRoomRestoreRedo); uvRoomRestoreRedo=null; }
            if (uvRoomStepPending != null)
            {
                var room = uvRoomStepPending; uvRoomStepPending = null; uvUndo.Add(room);
            }
            var owner=uvRoomRestoreOwner; int localVertex=uvRoomRestoreVertex;
            uvRoomRestoreOwner=null; uvRoomRestoreVertex=-1;
            if (owner && localVertex>=0)
            {
                var part=uvParts.Find(piece=>piece.Renderer==owner);
                if (part!=null && localVertex<part.Count)
                {
                    int island=uvIslands.IslandOf[part.Offset+localVertex];
                    if (island>=0) { uvPickIsland=true; SelectUvIsland(island); }
                }
            }
            if (step != null)
            {
                step.FromAfter = uvCopyFrom;
                uvUndo.Add(step);
            }
        }

        private void DropUvHistoryStash() { uvUndoStash = null; uvCopyStepPending = null; uvRoomStepPending = null; uvRoomRestoreOwner=null; uvRoomRestoreVertex=-1; uvRoomRestoreRedo=null; }

        // Undo (forward false) or redo the copied layers as one step, then the copy tracking with them.
        private bool MoveUvCopyStep(UvCopyStep step, bool forward)
        {
            var history = HistoryDocument;
            if (history == null || Busy || gesture) return false;
            if ((forward ? step.TokenOwner.RedoToken : step.TokenOwner.UndoToken) != step.Token ||
                (forward ? !multiHistory.CanRedo(history) : !multiHistory.CanUndo(history)))
            { Message(forward ? "The texture copy can no longer be redone." : "The texture copy can no longer be undone: a texture it went to changed since."); return false; }
            MoveTextureHistory(forward);
            if ((forward ? step.TokenOwner.UndoToken : step.TokenOwner.RedoToken) != step.Token) return false;
            uvCopyFrom = forward ? step.FromAfter : step.FromBefore;
            uvCopyCountedFor = null;
            RefreshModelPictureAfterUvChange();
            Message(forward ? "Copied the texture to the moved UVs again." : "Removed the copied texture. The island stays where you moved it; Copy texture to moved UVs is available again.");
            return true;
        }
    }
}
