using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private void DrawModelPreviewControls(UiTheme theme)
        {
            bool before=GUI.enabled;
            bool multi=MultiMeshPainting;
            GUILayout.BeginVertical(theme.OptionPanel);
            GUILayout.BeginHorizontal();
            GUILayout.Label("3D preview",theme.Heading,GUILayout.ExpandWidth(false));
            bool preview=GUILayout.Toggle(previewEnabled,new GUIContent("Preview while editing",
                "Show your paint on the model while editing. Turn off to see the original materials and keep your layers."),GUILayout.ExpandWidth(false));
            if(preview!=previewEnabled)
            {
                previewEnabled=preview;
                Attempt(delegate { if(preview){nextUpload=0;ApplyPreview();}else{ClearReferencePreviews();RestorePreview();} });
            }
            GUI.enabled=before && previewEnabled;
            bool shown=multi?multiReferences:singleReferences;
            bool next=GUILayout.Toggle(shown,new GUIContent(multi?"Show all material edits in this project":"Show all material edits",!previewEnabled?
                "Turn on Preview while editing to see other edited materials on the model.":(multi?
                "Show edited textures on visible, equipped items in this project. Only checked targets receive your stroke.":
                "See other edited materials alongside your current material. Starts on with In this project selected. Choose a smaller area using the dropdown.") +
                " Compatible materials can share one preview. Painting gets first use of memory. Other previews can shrink or wait for space."),GUILayout.ExpandWidth(false));
            if(next!=shown)
            {
                if(multi)multiReferences=next;else singleReferences=next;
                nextReferenceRefresh=0;
                if(!next){referenceScopeOpen=false;ClearReferencePreviews();}
            }
            bool scope=next && !multi;
            if(scope && workChooserWidth<620f){GUILayout.EndHorizontal();GUILayout.BeginHorizontal();}
            if(scope && GUILayout.Button(new GUIContent(ReferenceScopes[referenceScope]+(referenceScopeOpen?"  ▲":"  ▼"),
                "Choose where else to display edited materials on the character."),theme.JewelButtonsSelected[8],GUILayout.MinWidth(100)))referenceScopeOpen=!referenceScopeOpen;
            GUILayout.EndHorizontal();
            if(next && previewEnabled && referencePreviewsWaitingForMemory)
                GUILayout.Label("Some material previews are waiting for painting memory.",theme.MeshDetail);
            else if(next && previewEnabled && compactReferencePreviews)
                GUILayout.Label(new GUIContent("Some material previews are shown at reduced resolution.",
                    "To save memory, some previews average groups of texture pixels. Your edits and saved textures keep their full resolution."),theme.MeshDetail);
            if(next && previewEnabled && referencePreviewFailed)
                GUILayout.Label("Some material previews could not load. See Show latest event for details.",theme.MeshDetail);
            if(scope && previewEnabled && referenceScopeOpen)
                for(int i=0;i<ReferenceScopes.Length;i++)
                    if(GUILayout.Button(new GUIContent((i==referenceScope?"✓  ":"")+ReferenceScopes[i],ReferenceHelp[i]),i==referenceScope?theme.JewelButtonsSelected[8]:theme.JewelButtons[8]))
                    { referenceScope=i;referenceScopeOpen=false;nextReferenceRefresh=0; }
            GUI.enabled=before;
            if (studioItem != null) { GUILayout.EndVertical(); return; }
            // By Claude (0.44.4): moved here from under the editing switch, so it is always in view.
            GUILayout.BeginHorizontal();
            bool pauseBody=GUILayout.Toggle(disableBodyDynamics,new GUIContent("Disable body dynamic bones","Also pause the character's bust and bottom (siri) physics while editing, so the body holds still under the brush. Clothing physics always pauses while editing. Uncheck or stop editing to restore the body physics."),GUILayout.ExpandWidth(false));
            if(pauseBody!=disableBodyDynamics)Attempt(delegate{SetBodyDynamicsDisabled(pauseBody);});
            GUI.enabled=before && !Busy && !gesture;
            bool freezeAccessories=GUILayout.Toggle(freezeAccessoryPhysics,new GUIContent("Freeze accessory physics",
                "Keep all equipped accessories on this character in their current pose while editing. Turn this off or stop editing to let their motion resume."),GUILayout.ExpandWidth(false));
            if(freezeAccessories!=freezeAccessoryPhysics)Attempt(delegate{SetAccessoryPhysicsFrozen(freezeAccessories);});
            GUI.enabled=before;
            if(workChooserWidth<610f){GUILayout.EndHorizontal();GUILayout.BeginHorizontal();}
            GUILayout.Label("Clothing physics always pauses while editing.",theme.MeshDetail);
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();
        }
    }
}
