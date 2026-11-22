using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private void DrawAccessoryVisibilityActions(WorkGarment selected, UiTheme theme)
        {
            Transform root=selected==null ? null : selected.AccessoryRoot;
            bool multi=MultiMeshPainting;
            bool isolating=AccessoryIsolationActive;
            bool canIsolate=CanIsolateAccessories(root);
            string name=multi ? "Isolate checked accessories" : "Isolate accessory";
            string help=isolating ? "Turn off isolation. Use Restore visibility to clear individual eye changes as well." :
                !canIsolate ? (multi ? "Check a material on a visible accessory to isolate it." : "Choose a visible accessory to isolate it.") :
                multi ? "Keep checked accessories visible and temporarily hide the other accessories so they cannot block your brush." :
                "Keep this accessory visible and temporarily hide the other accessories so they cannot block your brush.";
            GUILayout.BeginHorizontal();
            bool before=GUI.enabled;
            GUI.enabled=before && (canIsolate || isolating);
            bool next=GUILayout.Toggle(isolating,new GUIContent(name,help));
            GUI.enabled=before;
            if(next!=isolating)Attempt(delegate{SetAccessoryIsolation(next,root);});
            DrawHideEverythingElseToggle(); // By Claude (0.50.64)
            DrawRestoreAccessoryVisibility(theme);
            GUILayout.EndHorizontal();
        }

        private void DrawRestoreAccessoryVisibility(UiTheme theme)
        {
            bool before=GUI.enabled;
            GUI.enabled=before && HasAccessoryVisibilityOverrides && !Busy && !gesture;
            if(GUILayout.Button(new GUIContent("Restore visibility",
                "End accessory isolation and undo all accessory eye changes made here. Any active garment isolation still applies. Accessories hidden by the game stay hidden."),theme.WrappedButton))
                Attempt(RestoreEditingAccessoryVisibility);
            GUI.enabled=before;
        }

        private void DrawAccessoryEye(WorkGarment item,UiTheme theme)
        {
            Transform root=item.AccessoryRoot;
            bool hidden=IsAccessoryTemporarilyHidden(root);
            bool available=CanToggleEditingAccessoryVisibility(root);
            string help=AccessoryHiddenByFullIsolation(root) ? "Hide everything else is keeping this accessory out of view. Turn it off to change this eye setting." :
                !available ? "This accessory's visibility is unavailable in the current view." :
                hidden ? "Show this accessory temporarily. Its painting checkmarks stay as they are." :
                "Hide this accessory temporarily so it cannot block your brush. Its painting checkmarks are kept.";
            bool before=GUI.enabled;
            GUI.enabled=before && available;
            if(GUILayout.Button(new GUIContent(available && !hidden ? theme.IconEye : theme.IconEyeOff,help),theme.LayerIconButton))
                Attempt(delegate{ToggleEditingAccessoryHidden(root);});
            GUI.enabled=before;
        }
    }
}
