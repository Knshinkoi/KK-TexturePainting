using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // By Claude (0.50.141): an amber SENT tag beside "Send UV changes to character" and
    // "Send normal changes to character". It stays for the rest of the project session
    // (until the project is reopened, closed or another one is opened) and reads
    // "SENT · edited since" after any later change of that kind, Undo and Redo included.
    internal sealed partial class TexturePaintingPanel
    {
        private bool uvSentThisProject, normalsSentThisProject, uvEditedSinceSend, normalsEditedSinceSend;
        private GUIStyle meshSentStyle;
        private static readonly Color MeshSentAmber = new Color(.91f, .70f, .36f); // the "Camera locked" color

        private void ResetMeshSendStatus()
        {
            uvSentThisProject = normalsSentThisProject = uvEditedSinceSend = normalsEditedSinceSend = false;
        }

        private void NoteMeshSent(bool normals)
        {
            if (normals) { normalsSentThisProject = true; normalsEditedSinceSend = false; }
            else { uvSentThisProject = true; uvEditedSinceSend = false; }
        }

        private void NoteMeshEditAfterSend(bool normals)
        {
            if (normals) { if (normalsSentThisProject) normalsEditedSinceSend = true; }
            else if (uvSentThisProject) uvEditedSinceSend = true;
        }

        internal static string MeshSentText(bool sent, bool editedSince)
        {
            return !sent ? null : editedSince ? "SENT · edited since" : "SENT";
        }

        internal static string MeshSentHint(bool normals, bool editedSince, bool studio)
        {
            string kind = normals ? "painted normals" : "UVs";
            string keep = studio ? "Save the Studio scene" : "Save the character card";
            if (editedSince)
                return "You changed the " + kind + " after the last send. Send again to put the newest changes on the character. " +
                    "If Send is unavailable, your " + kind + " already match what was sent. " + keep + " to keep what was sent.";
            return "The " + kind + " were sent to the character during this project session. " + keep +
                " to keep them. The tag clears when the project is reopened or another project is opened.";
        }

        // By Claude (0.50.143): in the UV editor and the Normals tool, a quiet line in place of the Send button,
        // so it does not read as an "apply" to press after every change.
        internal static string MeshSendPointer(bool normals)
        {
            return (normals ? "Painted normals" : "UV edits") + " are saved with the project. To keep them on the character after closing the project, use Save and export › Character mesh edits.";
        }

        private void DrawMeshSendPointer(bool normals, UiTheme theme)
        {
            if (!ProjectOpen || studioItem != null || !character) return;
            bool sent = normals ? normalsSentThisProject : uvSentThisProject, edited = normals ? normalsEditedSinceSend : uvEditedSinceSend;
            string tag = MeshSentText(sent, edited);
            GUILayout.Label(new GUIContent(MeshSendPointer(normals) + (tag != null ? "  ·  " + tag : ""), tag != null ? MeshSentHint(normals, edited, KKAPI.Studio.StudioAPI.InsideStudio) : null), theme.MeshDetail);
        }

        private void DrawMeshSentTag(bool normals)
        {
            bool sent = normals ? normalsSentThisProject : uvSentThisProject;
            bool edited = normals ? normalsEditedSinceSend : uvEditedSinceSend;
            string text = MeshSentText(sent, edited);
            if (text == null) return;
            if (meshSentStyle == null)
            {
                var texture = new Texture2D(3, 3, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
                Color fill = new Color(.18f, .13f, .05f);
                for (int y = 0; y < 3; y++) for (int x = 0; x < 3; x++) texture.SetPixel(x, y, x == 1 && y == 1 ? fill : MeshSentAmber);
                texture.filterMode = FilterMode.Point; texture.Apply(false, true);
                meshSentStyle = new GUIStyle(GUI.skin.box) { fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, wordWrap = false,
                    border = new RectOffset(1, 1, 1, 1), padding = new RectOffset(12, 12, 4, 4), margin = new RectOffset(4, 2, 4, 4) };
                meshSentStyle.normal.background = texture;
                meshSentStyle.normal.textColor = MeshSentAmber;
            }
            bool studio = KKAPI.Studio.StudioAPI.InsideStudio;
            GUILayout.Label(new GUIContent(text, MeshSentHint(normals, edited, studio)), meshSentStyle, GUILayout.Height(32), GUILayout.ExpandWidth(false));
        }
    }
}
