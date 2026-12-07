namespace ClothingFitPreview
{
    public sealed partial class Plugin
    {
        private TexturePaintingPanel texturePainting;

        private void EnsureTexturePaintingPanel()
        {
            if (texturePainting == null)
                texturePainting = new TexturePaintingPanel(
                    delegate(string value) { status = value; },
                    delegate(System.Collections.IEnumerator routine) { StartCoroutine(routine); });
        }

        private ChaControl PaintingSelection(out Studio.OCIItem item)
        {
            var selected = Character(out item);
            texturePainting.ResolveStudioSelection(ref selected, ref item);
            return selected;
        }

        private void DrawTexturePainting()
        {
            EnsureTexturePaintingPanel();
            texturePainting.LeaveIdle(); // By Claude (0.50.228): opening the window starts everything again
            texturePainting.BeginWorkHoverRepaint();
            // Painting retains its own character, target and pending-job guards.
            // There is no other tool with a competing preview in this edition.
            Studio.OCIItem item;
            texturePainting.Draw(theme, PaintingSelection(out item), true, window.width, item);
        }

        private void TickTexturePainting()
        {
            if (texturePainting == null) return;
            // By Claude (0.50.228): closed (not minimized) and nothing needs the plugin: go idle until it opens again.
            if (!visible && texturePainting.ReadyToIdle) { texturePainting.EnterIdle(); return; }
            texturePainting.LeaveIdle();
            Studio.OCIItem item;
            texturePainting.Tick(PaintingSelection(out item), visible, item);
        }

        private void StopTexturePainting()
        {
            if (texturePainting == null) return;
            texturePainting.StopEditing();
            Studio.OCIItem item;
            texturePainting.Tick(PaintingSelection(out item), false, item);
        }

        private void DisposeTexturePainting()
        {
            var previous = texturePainting;
            texturePainting = null;
            if (previous != null) previous.Dispose();
        }
    }
}
