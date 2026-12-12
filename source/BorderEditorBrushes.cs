using System;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // Use the Paint tools library and its thumbnail cache. Loading a stamp never
    // equips it on the character or changes the main tool's settings.
    internal sealed partial class TexturePaintingPanel
    {
        internal int BorderBrushCount { get { return 1+BrushTileCount; } }
        internal void ListBorderBrushes(bool refresh)
        {
            if(refresh || !brushFilesKnown)RefreshBrushFiles();
        }
        internal string BorderBrushName(int choice)
        {
            if(choice<0)return brushShapeName;
            if(choice==0)return "Round";
            if(IsBuiltInShapeChoice(choice))return BuiltInShapes.Names[choice-1];
            return choice<FileChoiceStart?sessionMotifName:BrushFileLabel(brushFiles[choice-FileChoiceStart]);
        }
        internal TextureBrushShape BorderBrush(int choice)
        {
            if(choice<0)return brushShape;
            if(choice==0)return null;
            if(IsBuiltInShapeChoice(choice))return BuiltInShape(choice-1);
            return choice<FileChoiceStart?sessionMotif:ReadBrushShape(brushFiles[choice-FileChoiceStart],false);
        }
        internal Texture BorderBrushPicture(int choice,ref bool loaded)
        {
            if(choice==0)return ToolCursorBadge.ToolbarRoundBrush();
            if(IsBuiltInShapeChoice(choice))return BuiltInShapeThumbnail(choice-1,ref loaded);
            return choice<FileChoiceStart?SessionMotifThumbnail():BrushThumbnail(brushFiles[choice-FileChoiceStart],ref loaded);
        }
        internal bool UnreadableBorderBrush(int choice)
        {
            return choice>=FileChoiceStart && brushThumbnailFailures.Contains(brushFiles[choice-FileChoiceStart]);
        }
    }

    internal sealed partial class BorderEditor
    {
        internal TexturePaintingPanel BrushSource;
        private bool showBrushLibrary;
        private int borderBrushChoice=-1,brushPage;
        private string borderBrushName;
        private GUIContent[] stampChoices;

        private void SelectBorderBrush(int choice)
        {
            // Read first. A missing or unreadable file must leave the current tip usable.
            TextureBrushShape next=BrushSource.BorderBrush(choice);
            borderBrushName=BrushSource.BorderBrushName(choice);
            equipped=next;tip=3;borderBrushChoice=choice;
            stampChoices=null;
            if(choice>=0)
            {
                string title=borderBrushName??"Current brush";
                stampChoices=(GUIContent[])Tips.Clone();
                stampChoices[3]=new GUIContent(title.Length>13?title.Substring(0,11)+"…":title,
                    "Stamp "+title+" on the pattern. Use Choose brush to pick another one.");
            }
            cursorTip=-2;maskTip=-1;cursorMask=null;
            showBrushLibrary=false;
            picker.Close();
        }

        private void DrawBrushChooser(UiTheme theme)
        {
            if(BrushSource==null)return;
            string name=borderBrushName??BrushSource.BorderBrushName(-1);
            string help=showBrushLibrary?"Close the list and keep the current brush.":
                "Choose a stamp for this pattern. Your brush in Paint tools stays the same. The current brush is "+name+".";
            if(GUILayout.Button(new GUIContent(showBrushLibrary?"Hide brushes  ▲":"Choose brush  ▼",help),
                showBrushLibrary?theme.BakeSettingOn:theme.BakeSetting,GUILayout.Width(132)))
                Later(delegate
                {
                    if(!showBrushLibrary){BrushSource.ListBorderBrushes(false);picker.Close();}
                    showBrushLibrary=!showBrushLibrary;
                });
        }

        private void DrawBrushLibrary(UiTheme theme)
        {
            if(BrushSource==null || !showBrushLibrary)return;
            int columns=Mathf.Max(1,Mathf.FloorToInt((window.width-80)/54));
            int count=BrushSource.BorderBrushCount,perPage=columns*2;
            int pages=(count+perPage-1)/perPage;
            brushPage=Mathf.Clamp(brushPage,0,pages-1);
            int first=brushPage*perPage,last=Math.Min(first+perPage,count);
            GUILayout.BeginHorizontal();
            string current=borderBrushName??BrushSource.BorderBrushName(-1);
            GUILayout.Label(new GUIContent("Stamp   "+current,"The brush used for the next stamp is "+current+"."),smallLabel,GUILayout.Width(Mathf.Max(90,window.width-502)));
            GUILayout.FlexibleSpace();
            if(GUILayout.Button(new GUIContent("Paint tools brush","Switch back to the brush you brought in from Paint tools."),theme.BakeSetting,GUILayout.Width(129)))
                Later(delegate{SelectBorderBrush(-1);});
            if(GUILayout.Button(new GUIContent("Refresh","Look for new brushes in the painting brushes folder."),theme.BakeSetting,GUILayout.Width(72)))
                Later(delegate
                {
                    BrushSource.ListBorderBrushes(true);
                    // File indices may have moved. Keep the loaded shape.
                    if(borderBrushChoice>BuiltInShapes.Names.Length)borderBrushChoice=-1;
                    brushPage=0;
                });
            if(pages>1)
            {
                using(new EditingUi.ToolScope(brushPage>0))
                    if(GUILayout.Button(new GUIContent("◀","Show the previous page of brushes."),theme.BakeSetting,GUILayout.Width(36)))Later(delegate{brushPage--;});
                GUILayout.Label((brushPage+1)+" / "+pages,iconName,GUILayout.Width(76));
                using(new EditingUi.ToolScope(brushPage+1<pages))
                    if(GUILayout.Button(new GUIContent("▶","Show the next page of brushes."),theme.BakeSetting,GUILayout.Width(36)))Later(delegate{brushPage++;});
            }
            GUILayout.EndHorizontal();
            Rect area=GUILayoutUtility.GetRect(1,count>columns?108:54,GUILayout.ExpandWidth(true));
            float pitch=area.width/columns;
            bool loaded=false;
            for(int i=first;i<last;i++)
            {
                int choice=i,n=i-first;
                Rect cell=new Rect(area.x+pitch*(n%columns),area.y+54*(n/columns)+2,pitch-4,50);
                bool selected=tip==3 && borderBrushChoice==choice;
                if(GUI.Button(cell,GUIContent.none,selected?theme.SubTabSelected:theme.WrappedButton))
                    Later(delegate{SelectBorderBrush(choice);});
                if(Event.current.type!=EventType.Repaint)continue;
                Texture picture=BrushSource.BorderBrushPicture(choice,ref loaded);
                bool failed=!picture && BrushSource.UnreadableBorderBrush(choice);
                if(picture)GUI.DrawTexture(new Rect(cell.center.x-20,cell.center.y-20,40,40),picture,ScaleMode.ScaleToFit);
                else GUI.Label(cell,failed?"!":"…",iconName);
                if(cell.Contains(Event.current.mousePosition))
                {
                    string name=BrushSource.BorderBrushName(choice);
                    UiExplanations.HintRect(cell,failed?"Could not read "+name+". Check the file, then click Refresh.":
                        "Use "+name+" for the next stamp. Your existing pattern stays as it is.",true);
                }
            }
        }
    }
}
