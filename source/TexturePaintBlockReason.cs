using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.278): finds why painting is blocked and shows it beside the blocked icon, in 3D and 2D.
    // The reason is read only while an icon says "no", a few times per second at most.
    internal sealed partial class TexturePaintingPanel
    {
        private readonly PaintBlockTimer modelBlock = new PaintBlockTimer(), canvasBlock = new PaintBlockTimer();
        private static GUIStyle blockTitle, blockFix;

        private bool StrokeTool { get { return tool == 0 || tool == 1 || tool == 4 || tool == 5 || tool == CloneTool; } }
        private bool SettingCloneSource(Event e) { return tool == CloneTool && WantsCloneSource(e.control); }

        // A locked layer's mask is locked with it.
        private static bool LayerLocked(TexturePaintDocument doc)
        { return doc.Active.Locked || (doc.ActiveIsMask && doc.Layers[doc.OwnerIndex(doc.ActiveLayer)].Locked); }

        private void ShowBlockReason(PaintBlockTimer timer, Vector2 pointer, Rect bounds, bool blocked, bool canvas, bool surfaceHit, int icon, PaintBlock quiet)
        {
            if (!blocked || !PaintBlockPreferences.Explain || AltKey.Held || (GUIUtility.hotControl != 0 && GUIUtility.hotControl != paintHotControl))
            { timer.Clear(); return; }
            float now = Time.realtimeSinceStartup;
            int key = icon | tool << 8 | (surfaceHit ? 1 << 16 : 0) | (enabled ? 1 << 17 : 0);
            if (timer.Update(key, Time.frameCount, now, pointer.x, pointer.y, Input.GetMouseButtonDown(0)))
            {
                PaintBlock reason = default(PaintBlock);
                // A mesh removed this frame only means there is nothing to say yet.
                blockFront = null;
                try { reason = FindBlockReason(canvas, surfaceHit, pointer, quiet); } catch (Exception) { }
                timer.Read(reason, now);
                RememberBlock(reason); // By Claude (0.50.283): offered first in Find an option
            }
            if (timer.Shown) DrawBlockLabel(pointer, bounds, timer.Block);
        }

        // quiet: what QuietRefusal already found for the icon.
        private PaintBlock FindBlockReason(bool canvas, bool surfaceHit, Vector2 pointer, PaintBlock quiet)
        {
            bool multi = PaintAcrossCheckedMeshes && !canvas;
            if (!enabled) return canvas || PointerNearTarget(pointer) ? PaintBlock.EditingOff : default(PaintBlock);
            if (characterReloadPending) return PaintBlock.Reloading;
            if (PaintSourceBlocked) return PaintBlock.Changed(paintSourceNotice);
            if (canvas ? TargetHidden : PaintTargetsHidden) return PaintBlock.Hidden(multi ? null : BlockMeshName(target, slot));
            if (MultiMeshPainting && !PaintAcrossCheckedMeshes && !HasCheckedPaintFocus) return PaintBlock.NotChecked;
            if (!CanEditTarget) return PaintBlock.TargetLost;
            if (Busy && !gesture && !canvasStroke) return PaintBlock.Working;
            if (surface == null || !textureGeometryReady) return PaintBlock.Preparing;
            if (canvas && tool == 3 && (composing || document.HasDirty)) return PaintBlock.Working;
            if (BakeDecisionPending && tool != 3 && (canvas || tool != PathTool) && !PickingReliefColor) return PaintBlock.Bake;

            if ((StrokeTool || tool == PathTool) && !SettingCloneSource(Event.current))
            {
                if (!canvas && !multi && TiledPaintTarget) return PaintBlock.Tiled(BlockMeshName(target, slot));
                if (multi && paintRayTiledBlocked)
                    return PaintBlock.Tiled(tiledRayPart == null ? null : BlockMeshName(tiledRayPart.Renderer, tiledRayPart.Slot));
                PaintBlock stroke = StrokeReason(multi);
                if (!stroke.Found) stroke = StrokeRefusal(multi, canvas); // By Claude (0.50.279)
                // In 3D these wait until the pointer is over a mesh: the empty background needs no words.
                bool overMesh = true;
                if (stroke.Found && !canvas && !surfaceHit) MeshUnderPointerReason(pointer, multi, out overMesh);
                if (stroke.Found) return overMesh ? stroke : default(PaintBlock);
            }
            if (canvas || surfaceHit || (!StrokeTool && quiet.Found)) return quiet;
            if (!multi && surface.MissingHairGlossUvs && tool != NormalsTool) return PaintBlock.MissingUvs(MissingHairGlossUvsMessage);
            bool over;
            return MeshUnderPointerReason(pointer, multi, out over);
        }

        // Layers, masks and the color selection: the same for the whole model.
        private PaintBlock StrokeReason(bool multi)
        {
            if (!multi)
            {
                bool ownerLocked = document.ActiveIsMask && document.Layers[document.OwnerIndex(document.ActiveLayer)].Locked;
                if (LayerLocked(document))
                    return PaintBlock.Layer((ownerLocked ? document.Layers[document.OwnerIndex(document.ActiveLayer)] : document.Active).Name, null, 0, false, ownerLocked);
                if (!document.Active.Visible) return PaintBlock.Layer(document.Active.Name, null, 0, true, false);
            }
            else if (tool != PathTool)
            {
                PaintBlock layers = CheckedLayerReason(false);
                if (!layers.Found) layers = CheckedLayerReason(true);
                if (layers.Found) return layers;
            }
            return default(PaintBlock);
        }

        // With editing off the model may be moving, so its box is enough here.
        private bool PointerNearTarget(Vector2 pointer)
        {
            Camera camera = Camera.main;
            return camera && target && target.bounds.IntersectRay(ScreenRay(camera, pointer));
        }

        // The first checked mesh whose layer is locked (or hidden), and how many other meshes share the problem.
        private PaintBlock CheckedLayerReason(bool hidden)
        {
            MultiPaintTarget first = null; int more = 0;
            var seen = new HashSet<Renderer>();
            foreach (var part in multiTargets)
            {
                if (!part.Visible || part.Document == null || !(hidden ? !part.Document.Active.Visible : LayerLocked(part.Document))) continue;
                if (!seen.Add(part.Renderer)) continue;
                if (first == null) first = part; else more++;
            }
            if (first == null) return default(PaintBlock);
            TexturePaintDocument doc = first.Document;
            bool owner = !hidden && doc.ActiveIsMask && doc.Layers[doc.OwnerIndex(doc.ActiveLayer)].Locked;
            return PaintBlock.Layer((owner ? doc.Layers[doc.OwnerIndex(doc.ActiveLayer)] : doc.Active).Name, BlockMeshName(first.Renderer, first.Slot), more, hidden, owner);
        }

        // Nothing paintable under the pointer: name the mesh in front of it, or the mesh that isn't a target.
        // Over the empty background there is nothing to explain.
        private PaintBlock MeshUnderPointerReason(Vector2 pointer, bool multi, out bool overMesh)
        {
            overMesh = false;
            Camera camera = Camera.main;
            if (!camera) return default(PaintBlock);
            Ray ray = ScreenRay(camera, pointer);
            float painted = float.PositiveInfinity;
            TexturePaintSurface.Hit hit;
            if (multi)
            {
                CollectMultiBlockers(camera, tool == NormalsTool);
                foreach (var part in multiViewTargets)
                    if (part.Visible && part.Surface != null && part.Surface.Surface != null && part.Surface.Raycast(ray, out hit))
                        painted = Mathf.Min(painted, Vector3.Dot(hit.Point - ray.origin, ray.direction));
            }
            else
            {
                // The same list the pointer test of this tool uses, so it is not collected twice.
                CollectSingleBlockers(camera, tool == PathTool || (tool == 2 && (SelectingFacesOrIslands || PickingSelectionColor)));
                if (surface.Raycast(ray, out hit)) painted = Vector3.Dot(hit.Point - ray.origin, ray.direction);
            }
            MultiBlocker front = null;
            float nearest = painted;
            BrushSurface.Hit frontHit = default(BrushSurface.Hit);
            foreach (var blocker in multi ? multiBlockers : singleBlockers)
            {
                float enter; BrushSurface.Hit found;
                if (!blocker.Renderer || !blocker.Renderer.enabled || !blocker.Renderer.gameObject.activeInHierarchy ||
                    !blocker.Bounds.IntersectRay(ray, out enter) || enter >= nearest) continue;
                blocker.Capture();
                if (blocker.Unreadable) { front = blocker; nearest = enter; }
                else if (blocker.Tree.Raycast(ray, nearest, out found) && found.Distance < nearest) { front = blocker; nearest = found.Distance; frontHit = found; }
            }
            overMesh = front != null || !float.IsPositiveInfinity(painted);
            if (front == null) return default(PaintBlock);
            blockFront = front;
            string name = BlockMeshName(front.Renderer, front.Slot), target = multi ? null : BlockMeshName(this.target, slot);
            if (float.IsPositiveInfinity(painted)) return PaintBlock.OtherMesh(name, target, multi);
            PaintBlock cover = SeeThroughReason(front, frontHit, name, target); // By Claude (0.50.282)
            return cover.Found ? cover : PaintBlock.Covered(name, target, multi);
        }

        private MultiBlocker blockFront; // the mesh under the pointer, while its reason is being written

        // By Claude (0.50.279): the short name, or with its mesh when another mesh in the message (or a checked
        // one) has the same short name, as in "Face (cf_O_face)". Mesh names are the ones the 2D view shows.
        private string BlockMeshName(Renderer piece, int index)
        {
            if (!piece) return TargetName(piece, index);
            string owner = BlockOwner(piece);
            bool another = false, sameMesh = false;
            if (PaintAcrossCheckedMeshes) foreach (var part in multiTargets) CompareBlockName(piece, index, owner, part.Renderer, part.Slot, ref another, ref sameMesh);
            else CompareBlockName(piece, index, owner, target, slot, ref another, ref sameMesh);
            if (blockFront != null) CompareBlockName(piece, index, owner, blockFront.Renderer, blockFront.Slot, ref another, ref sameMesh);
            if (another) return PaintBlock.DistinctLabel(owner, piece.name, sameMesh ? index + 1 : 0);
            return owner.StartsWith("the ", StringComparison.Ordinal) ? owner : TargetName(piece, index);
        }
        private void CompareBlockName(Renderer piece, int index, string owner, Renderer other, int otherIndex, ref bool another, ref bool sameMesh)
        {
            if (!other || (other == piece && otherIndex == index) || !PaintBlock.SameLabel(owner, BlockOwner(other))) return;
            another = true;
            sameMesh |= other == piece || other.name == piece.name;
        }
        private string BlockOwner(Renderer piece)
        {
            if (character && piece == character.rendBody) return "the body";
            if (character && piece == character.rendFace) return "the face";
            string owner = MeshOwnerLabel(piece);
            return owner.Length == 0 ? piece.name : owner;
        }

        // Beside the icon; on the other side of the pointer when there is no room. Takes no input.
        private static void DrawBlockLabel(Vector2 pointer, Rect bounds, PaintBlock block)
        {
            if (blockTitle == null)
            {
                blockTitle = new GUIStyle { fontSize = 12, fontStyle = FontStyle.Bold, wordWrap = true, alignment = TextAnchor.UpperLeft };
                blockTitle.normal.textColor = new Color(1f, .86f, .91f, 1);
                blockFix = new GUIStyle { fontSize = 12, wordWrap = true, alignment = TextAnchor.UpperLeft };
                blockFix.normal.textColor = new Color(.80f, .87f, .94f, 1);
            }
            var title = new GUIContent(block.Title); var fix = new GUIContent(block.Fix ?? "");
            float room = Mathf.Max(40f, Mathf.Min(280f, bounds.width - 24f));
            float width = Mathf.Min(room, Mathf.Ceil(Mathf.Max(blockTitle.CalcSize(title).x, blockFix.CalcSize(fix).x)) + 2f);
            float titleHeight = blockTitle.CalcHeight(title, width), fixHeight = fix.text.Length == 0 ? 0f : blockFix.CalcHeight(fix, width) + 2f;
            Rect box = PointerSpace.Label(pointer, bounds, PointerSpace.Block(pointer, bounds, block.Warning, false), width + 16f, titleHeight + fixHeight + 12f); // By Claude (0.50.288)
            Color before = GUI.color;
            try
            {
                GUI.color = block.Warning ? new Color(.94f, .75f, .25f, 1) : new Color(.93f, .36f, .44f, 1); GUI.DrawTexture(box, Texture2D.whiteTexture);
                GUI.color = new Color(.035f, .055f, .085f, 1); GUI.DrawTexture(new Rect(box.x + 1, box.y + 1, box.width - 2, box.height - 2), Texture2D.whiteTexture);
                GUI.color = Color.white;
                GUI.Label(new Rect(box.x + 8, box.y + 6, width, titleHeight), title, blockTitle);
                if (fixHeight > 0) GUI.Label(new Rect(box.x + 8, box.y + 8 + titleHeight, width, fixHeight), fix, blockFix);
            }
            finally { GUI.color = before; }
        }
    }
}
