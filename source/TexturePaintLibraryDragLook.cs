using System;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.96): what you see while dragging projects into folders.
    // A card under the pointer (a short stack with a count when several are moved), the picked-up
    // rows faded with a dashed outline, every folder outlined as a drop place, the folder under the
    // pointer filled, and a short flash on the folder that received the drop. Look only: the move
    // itself is Codex's HandleProjectDrag.
    internal sealed partial class TexturePaintingPanel
    {
        private static readonly Color DropTeal = new Color(.32f, .90f, .78f, 1f);
        private static readonly Color DropTealBright = new Color(.56f, .96f, .87f, 1f);
        private Guid? dropFlashFolder;
        private float dropFlashTime;
        private GUIStyle dragGhostText, dragGhostBadge, dragHintStyle;

        private bool IsDraggedProject(TextureProject item)
        {
            if (!draggingProjects || pressedProject == null || item == null) return false;
            return selectedProjectFolders.Contains(pressedProject.Folder)
                ? selectedProjectFolders.Contains(item.Folder)
                : SameProject(item, pressedProject);
        }

        private int DraggedProjectCount()
        {
            if (pressedProject == null || savedProjects == null || !selectedProjectFolders.Contains(pressedProject.Folder)) return 1;
            int count = 0;
            foreach (var p in savedProjects) if (selectedProjectFolders.Contains(p.Folder)) count++;
            return Math.Max(1, count);
        }

        private string DropFolderName(Guid id)
        {
            if (id == Guid.Empty || library == null) return "Projects";
            try
            {
                string path = library.FolderPath(id);
                int cut = path.LastIndexOf(" / ", StringComparison.Ordinal);
                return cut < 0 ? path : path.Substring(cut + 3);
            }
            catch (Exception) { return "this folder"; }
        }

        private static void DrawFrame(Rect r, float width, Color color)
        {
            Color before = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(new Rect(r.x, r.y, r.width, width), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(r.x, r.yMax - width, r.width, width), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(r.x, r.y, width, r.height), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(r.xMax - width, r.y, width, r.height), Texture2D.whiteTexture);
            GUI.color = before;
        }

        // DrawDashedFrame is shared with the Layers panel (TexturePaintLayersPanel.cs).

        // A picked-up row: faded, with a dashed outline in the selection colour.
        private void FadeDraggedRow(Rect row, UiTheme theme)
        {
            Color before = GUI.color;
            GUI.color = new Color(.04f, .06f, .11f, .62f);
            GUI.DrawTexture(row, Texture2D.whiteTexture);
            GUI.color = before;
            Color accent = theme.Accent; accent.a = .8f;
            DrawDashedFrame(row, accent);
        }

        // Every folder (and Up) is outlined during a drag; the one under the pointer is filled.
        private static void DrawDropZone(Rect bounds, bool hot)
        {
            Color before = GUI.color;
            GUI.color = hot ? new Color(DropTeal.r, DropTeal.g, DropTeal.b, .45f) : new Color(DropTeal.r, DropTeal.g, DropTeal.b, .08f);
            GUI.DrawTexture(bounds, Texture2D.whiteTexture);
            GUI.color = before;
            if (hot) DrawFrame(bounds, 2f, DropTealBright);
            else DrawDashedFrame(bounds, new Color(DropTeal.r, DropTeal.g, DropTeal.b, .75f));
        }

        // The folder that received a drop flashes for a moment.
        private void DrawDropFlash(Rect bounds, Guid id)
        {
            if (!dropFlashFolder.HasValue || dropFlashFolder.Value != id) return;
            float t = (Time.unscaledTime - dropFlashTime) / .45f;
            if (t >= 1f || t < 0f) { dropFlashFolder = null; return; }
            Color before = GUI.color;
            GUI.color = new Color(DropTeal.r, DropTeal.g, DropTeal.b, .55f * (1f - t));
            GUI.DrawTexture(bounds, Texture2D.whiteTexture);
            GUI.color = before;
            DrawFrame(bounds, 2f, new Color(DropTealBright.r, DropTealBright.g, DropTealBright.b, 1f - t));
        }

        private void NoteDropFlash(Guid id)
        {
            dropFlashFolder = id;
            dropFlashTime = Time.unscaledTime;
        }

        private GUIStyle DragHintStyle(UiTheme theme)
        {
            if (dragHintStyle == null)
            {
                dragHintStyle = new GUIStyle(theme.ProjectSmall);
                dragHintStyle.normal.textColor = DropTealBright;
            }
            return dragHintStyle;
        }

        // Called by the window after its content, in window coordinates, so the card is drawn on top.
        internal void DrawProjectDragGhost(UiTheme theme, Rect window)
        {
            if (!draggingProjects || pressedProject == null || Event.current.type != EventType.Repaint) return;
            if (dragGhostText == null)
            {
                dragGhostText = new GUIStyle(theme.ProjectSmall) { alignment = TextAnchor.MiddleLeft, wordWrap = false, clipping = TextClipping.Clip };
                dragGhostBadge = new GUIStyle(theme.ProjectSmall) { alignment = TextAnchor.MiddleCenter, wordWrap = false, fontStyle = FontStyle.Bold };
                dragGhostBadge.normal.textColor = Color.white;
            }
            int count = DraggedProjectCount();
            bool hot = hoveredDropFolder.HasValue;
            string text = hot ? "Move " + (count == 1 ? "" : count + " ") + "to " + DropFolderName(hoveredDropFolder.Value)
                : count > 1 ? pressedProject.Name + "  + " + (count - 1) + " more" : pressedProject.Name;
            dragGhostText.normal.textColor = hot ? DropTealBright : Color.white;
            float width = Mathf.Clamp(dragGhostText.CalcSize(new GUIContent(text)).x + 46f, 170f, 300f), height = 34f;

            Vector2 m = Event.current.mousePosition;
            Rect card = new Rect(m.x + 16f, m.y + 12f, width, height);
            if (card.xMax > window.xMax - 6f) card.x = m.x - 16f - width;
            if (card.yMax > window.yMax - 6f) card.y = m.y - 12f - height;
            card.x = Mathf.Max(window.x + 4f, card.x); card.y = Mathf.Max(window.y + 4f, card.y);

            Color before = GUI.color;
            for (int k = Mathf.Min(count, 3) - 1; k > 0; k--)
            {
                GUI.color = new Color(before.r, before.g, before.b, .55f);
                GUI.Box(new Rect(card.x + k * 4f, card.y + k * 4f, card.width, card.height), GUIContent.none, theme.ProjectSelectedRow);
            }
            GUI.color = new Color(before.r, before.g, before.b, .95f);
            GUI.Box(card, GUIContent.none, theme.ProjectSelectedRow);

            ProjectSummary s;
            ProjectKind kind = projectSummaries.TryGetValue(pressedProject.Folder, out s) ? s.Kind : ProjectKind.Unspecified;
            GUI.color = before * (kind == ProjectKind.Item ? new Color(.40f, .88f, .81f) : kind == ProjectKind.Character ? new Color(.78f, .70f, 1f) : Color.white);
            GUI.DrawTexture(new Rect(card.x + 1f, card.y + 2f, 3f, card.height - 4f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(card.x + 9f, card.center.y - 9f, 18f, 18f),
                kind == ProjectKind.Item ? theme.ProjectItemIcon : kind == ProjectKind.Character ? theme.ProjectCharacterIcon : theme.ProjectFolderIcon);
            GUI.color = before;
            GUI.Label(new Rect(card.x + 32f, card.y, card.width - 40f, card.height), text, dragGhostText);

            if (count > 1)
            {
                string number = count.ToString();
                float bw = Mathf.Max(20f, dragGhostBadge.CalcSize(new GUIContent(number)).x + 10f);
                Rect badge = new Rect(card.xMax - bw + 8f, card.y - 9f, bw, 20f);
                GUI.color = theme.Accent;
                GUI.DrawTexture(badge, Texture2D.whiteTexture);
                GUI.color = before;
                GUI.Label(badge, number, dragGhostBadge);
            }
        }
    }
}
