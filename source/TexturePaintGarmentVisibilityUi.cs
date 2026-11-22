using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private bool garmentIsolationOptionsOpen;

        // By Claude (0.50.64): "Hide everything else" sits on the Isolate row (garments and accessories),
        // always visible and greyed out until isolation is on, so the related option is found right away.
        // When no Isolate row is drawn this frame (targets folded, or Body/Hair browsed), the Work view
        // draws it below the targets instead, so it can always be reached.
        private bool hideEverythingDrawnInRow;

        private void DrawHideEverythingElseToggle()
        {
            hideEverythingDrawnInRow = true;
            bool before = GUI.enabled;
            bool usable = CanHideEverythingElse || HideEverythingElse;
            GUI.enabled = before && usable && !Busy && !gesture;
            bool hide = GUILayout.Toggle(HideEverythingElse, new GUIContent("Hide everything else", usable
                ? "Keep the isolated meshes in view and temporarily hide the rest of this character, including the body, face, and hair. Hidden parts stay out of the brush's way. Turn this off to return to your previous focused view."
                : "Available once a garment or an accessory is isolated: it then also hides the body, face, hair and everything else, so only what you isolated stays in view."),
                GUILayout.ExpandWidth(false));
            GUI.enabled = before;
            if (usable && hide != HideEverythingElse) Attempt(delegate { SetHideEverythingElse(hide); });
        }

        private void DrawGarmentIsolationControls(int clothingSlot, Renderer browsedMesh, UiTheme theme)
        {
            bool isolating = GarmentIsolationActive;
            bool meshesOnly = GarmentIsolationMeshesOnly;
            bool canIsolate = CanIsolateGarments(clothingSlot, browsedMesh, meshesOnly);
            bool before = GUI.enabled;
            string meshScope = MultiMeshPainting ? "Checked meshes" : "Selected mesh";
            string start = MultiMeshPainting ? "Check a material on a visible garment mesh to isolate it." :
                meshesOnly ? "Choose a visible garment mesh to isolate it." : "Choose a visible garment to isolate it.";
            GUILayout.BeginHorizontal();
            GUI.enabled = before && (isolating || canIsolate);
            bool next = GUILayout.Toggle(isolating, new GUIContent("Isolate", isolating ?
                "Turn off garment isolation. Any active accessory isolation still applies." :
                canIsolate ? "Temporarily hide other garment meshes so they cannot block the brush. Your painting checkmarks stay the same." : start),
                GUILayout.ExpandWidth(false));
            GUI.enabled = before;
            if (next != isolating) Attempt(delegate { SetGarmentIsolation(next, clothingSlot, browsedMesh, meshesOnly); });
            DrawHideEverythingElseToggle(); // By Claude (0.50.64)
            string scope = meshesOnly ? meshScope : "Whole garment";
            if (GUILayout.Button(new GUIContent(scope + (garmentIsolationOptionsOpen ? "  ▲" : "  ▼"),
                "Choose which garment meshes stay visible when you isolate. This changes what you see while painting."),
                theme.SubTabSelected))
                garmentIsolationOptionsOpen = !garmentIsolationOptionsOpen;
            DrawRestoreGarmentVisibility(theme, false);
            GUILayout.EndHorizontal();

            if (!garmentIsolationOptionsOpen) return;
            GUILayout.BeginHorizontal();
            DrawGarmentIsolationScope("Whole garment", MultiMeshPainting ?
                "Keep every visible mesh in each garment with a checked target." :
                "Keep every visible mesh in the garment you are browsing.",
                clothingSlot, browsedMesh, false, theme);
            DrawGarmentIsolationScope(meshScope, MultiMeshPainting ?
                "Keep only the checked garment meshes visible." : "Keep only the selected garment mesh visible.",
                clothingSlot, browsedMesh, true, theme);
            GUILayout.EndHorizontal();
        }

        private void DrawGarmentIsolationScope(string label, string help, int clothingSlot, Renderer browsedMesh,
            bool meshesOnly, UiTheme theme)
        {
            bool before = GUI.enabled;
            bool active = GarmentIsolationActive;
            bool available = !active || CanIsolateGarments(clothingSlot, browsedMesh, meshesOnly);
            bool selected = GarmentIsolationMeshesOnly == meshesOnly;
            GUI.enabled = before && (selected || available);
            if (GUILayout.Button(new GUIContent(label, available || selected ? help :
                (MultiMeshPainting ? "Check a material on a visible garment mesh to use this scope." :
                    "Choose a visible garment mesh to use this scope.")), selected ? theme.SubTabSelected : theme.SubTab))
            {
                garmentIsolationOptionsOpen = false;
                if (!selected) Attempt(delegate { SetGarmentIsolation(active, clothingSlot, browsedMesh, meshesOnly); });
            }
            GUI.enabled = before;
        }

        private void DrawRestoreGarmentVisibility(UiTheme theme, bool nameGarments)
        {
            bool before = GUI.enabled;
            GUI.enabled = before && GarmentIsolationActive && !Busy && !gesture;
            if (GUILayout.Button(new GUIContent(nameGarments ? "Restore garment visibility" : "Restore visibility",
                "End garment isolation. Any active accessory isolation and accessory eye settings still apply. The game's clothing state is kept."),
                theme.WrappedButton, GUILayout.ExpandWidth(nameGarments)))
                Attempt(RestoreEditingGarmentVisibility);
            GUI.enabled = before;
        }
    }
}
