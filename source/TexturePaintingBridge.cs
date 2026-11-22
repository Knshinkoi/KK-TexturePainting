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

        private void DrawTexturePainting()
        {
            EnsureTexturePaintingPanel();
            texturePainting.BeginWorkHoverRepaint();
            // Painting retains its own character, target and pending-job guards.
            // There is no other tool with a competing preview in this edition.
            texturePainting.Draw(theme, Character(), true, window.width);
        }

        private void TickTexturePainting()
        {
            if (texturePainting != null)
                texturePainting.Tick(Character(), visible);
        }

        private void StopTexturePainting()
        {
            if (texturePainting == null) return;
            texturePainting.StopEditing();
            texturePainting.Tick(Character(), false);
        }

        private void DisposeTexturePainting()
        {
            var previous = texturePainting;
            texturePainting = null;
            if (previous != null) previous.Dispose();
        }
    }
}
