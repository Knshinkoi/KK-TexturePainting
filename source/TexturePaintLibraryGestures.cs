using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private readonly HashSet<Guid> selectedLibraryFolders=new HashSet<Guid>();
        private Guid? hoveredDropFolder;
        private int projectDragControl;
        private Vector2 projectDragStart;
        private TextureProject pressedProject;
        private bool draggingProjects;

        private static string Quantity(int count,string noun) { return count+" "+noun+(count==1?"":"s"); }

        private void SelectLibraryFolder(Guid id,bool additive)
        {
            if (!additive) { selectedLibraryFolders.Clear(); selectedProjectFolders.Clear(); }
            if (!selectedLibraryFolders.Remove(id)) selectedLibraryFolders.Add(id);
            renameProject=null;
            pendingInspect=savedProjects.Find(p=>selectedProjectFolders.Contains(p.Folder));
            pendingInspectSet=true;
        }

        private void BeginProjectDrag(TextureProject item)
        {
            if (library==null) return;
            pressedProject=item;
            projectDragStart=InspectionScreenPoint(Event.current.mousePosition); // By Claude (0.50.198)
            projectDragControl=GUIUtility.hotControl;
            draggingProjects=false;
        }

        private void CancelProjectDrag()
        {
            if (pressedProject!=null && GUIUtility.hotControl==projectDragControl) GUIUtility.hotControl=0;
            pressedProject=null;
            projectDragControl=0;
            draggingProjects=false;
        }

        private void RegisterLibraryDrop(Guid id)
        {
            var e=Event.current;
            if (e.type==EventType.Repaint) DrawDropFlash(GUILayoutUtility.GetLastRect(),id); // By Claude (0.50.96)
            if (!draggingProjects || !GUI.enabled || (e.type!=EventType.Repaint && e.type!=EventType.MouseUp)) return;
            Rect bounds=GUILayoutUtility.GetLastRect();
            bool inside=bounds.Contains(Event.current.mousePosition) &&
                (!haveInspectionScrollBounds || inspectionScrollBounds.Contains(InspectionScreenPoint(Event.current.mousePosition))); // By Claude (0.50.198)
            if (inside) hoveredDropFolder=id;
            // By Claude (0.50.96): every drop place is outlined during a drag; the one under the pointer is filled.
            if (Event.current.type==EventType.Repaint) DrawDropZone(bounds,inside);
        }

        private void HandleProjectDrag()
        {
            if (pressedProject==null) return;
            var e=Event.current;
            // By Claude (0.50.96): Backspace or a right-click cancels (never Escape in this plugin).
            if ((e.rawType==EventType.KeyDown && e.keyCode==KeyCode.Backspace) || (e.rawType==EventType.MouseDown && e.button==1))
            {
                if (draggingProjects) browserNote="Move cancelled.";
                CancelProjectDrag();
                if (e.type!=EventType.Used) e.Use();
                return;
            }
            if (GUIUtility.hotControl!=projectDragControl || !GUI.enabled) { CancelProjectDrag(); return; }
            if (e.type==EventType.MouseDrag && e.button==0)
            {
                bool was=draggingProjects;
                draggingProjects|=(InspectionScreenPoint(e.mousePosition)-projectDragStart).sqrMagnitude>=25f;
                if (draggingProjects && !was) GUIUtility.keyboardControl=0; // By Claude (0.50.96): Backspace cancels the drag, it doesn't edit a text box
                if (draggingProjects) e.Use();
            }
            if (e.rawType!=EventType.MouseUp || e.button!=0) return;
            if (!draggingProjects)
            {
                // Let the originating IMGUI button receive the click and release its own capture.
                pressedProject=null; projectDragControl=0;
                return;
            }
            if (hoveredDropFolder.HasValue && e.type==EventType.MouseUp)
            {
                Guid destination=hoveredDropFolder.Value;
                NoteDropFlash(destination); // By Claude (0.50.96)
                var chosen=selectedProjectFolders.Contains(pressedProject.Folder)
                    ? savedProjects.FindAll(p=>selectedProjectFolders.Contains(p.Folder))
                    : new List<TextureProject>{pressedProject};
                var snapshot=library;
                pendingLibraryAction=delegate
                {
                    UseLibraryChange(snapshot.Move(chosen,destination));
                    browserNote="Moved "+Quantity(chosen.Count,"project")+" to "+library.FolderPath(destination)+".";
                };
            }
            CancelProjectDrag();
            if (e.type!=EventType.Used) e.Use();
        }

        private void ConfirmLibraryDeletion()
        {
            var snapshot=library;
            var plan=snapshot.PlanDeletion(libraryFolder,selectedLibraryFolders,selectedProjectFolders,savedProjects);
            bool one=plan.Selected.Count==1;
            var names=plan.Selected.ConvertAll(f=>f.Name);
            string noun=one?"folder":"folders";
            string body=String.Join(", ",names.ToArray())+"\n\nKeep contents moves the projects and subfolders up one level to "+
                snapshot.FolderPath(plan.Parent)+".\nDelete with contents removes "+Quantity(plan.Branch.Count,"folder")+" and "+
                Quantity(plan.All.Count+plan.Unreadable,"project")+", including nested contents. Exported PNGs are kept.";
            if (plan.Explicit.Count!=0)
                body+="\n\nSeparately selected for deletion with either choice: "+String.Join(", ",plan.Explicit.ConvertAll(p=>p.Name).ToArray())+".";
            if (plan.Unreadable!=0) body+="\nAn unreadable project prevents deletion with contents.";
            bool containsOpen=plan.All.Exists(p=>SameProject(p,ActiveProject));
            if (containsOpen) body+="\nClose the open project in Work to enable deletion with contents.";
            AskProject(one?"Do you want to delete this folder and all its contents?":"Do you want to delete these folders and all their contents?",
                body,"Delete "+noun+" only (keep contents)",delegate { ApplyLibraryDeletion(snapshot,plan,true); },
                "Delete "+noun+" and contents",delegate { ApplyLibraryDeletion(snapshot,plan,false); });
            projectPromptAlternativeEnabled=plan.Unreadable==0 && !containsOpen;
        }

        private void ApplyLibraryDeletion(TextureProjectLibrary snapshot,TextureProjectLibrary.Deletion plan,bool keep)
        {
            try
            {
                snapshot.ApplyDeletion(plan,keep,ActiveProject);
                selectedLibraryFolders.Clear();
                selectedProjectFolders.Clear();
                browserNote="Deleted "+Quantity(keep?plan.Selected.Count:plan.Branch.Count,"folder")+" and "+
                    Quantity(keep?plan.Explicit.Count:plan.All.Count,"project")+".";
            }
            finally { RefreshProjectList(); }
        }
    }
}
