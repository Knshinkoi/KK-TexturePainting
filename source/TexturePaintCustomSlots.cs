using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private const int FirstCustomTextureMode = HairGlossMode + 1;
        private string customTextureName = "";
        private string customTextureError;
        private readonly List<int> openedCustomSlots = new List<int>();
        private Renderer customSlotOwner;
        private int customSlotMaterialIndex;
        private Material customSlotMaterial;
        private enum SlotListPurpose { Closed, Edit, Guide, Transfer, ColorSource }
        private SlotListPurpose slotListPurpose;
        private float customSlotTabY, guideSlotButtonY;
        private const int VisibleSlotRows = 7;
        private string slotSearch = "";
        // By Claude (0.50.291): what the list shows while searching: opened slots and the other ones this material has.
        private struct SlotRow { internal int Choice; internal string Property; internal string Name { get { return Property.Substring(1); } } }
        private readonly List<SlotRow> slotRows = new List<SlotRow>();
        private readonly List<string> materialSlots = new List<string>(), nearSlots = new List<string>();
        private Material materialSlotsOf;
        private string materialSlotsShader;
        private int materialSlotsKnown = -1;
        private Vector2 customSlotScroll;
        internal Rect customSlotBounds;
        private const int CustomSlotWindowId = 0x434650E;
        private readonly Rect[] customSlotObstacles = new Rect[7];
        // By Claude (0.50.183): the silver pop-out. Fixed list height (it scrolls), so many slots never grow it.
        private const float SlotHeaderHeight = 24, SlotRowHeight = 28, SlotPopoutWidth = 252;
        // By Claude (0.50.184): text fields as tall as the game's font needs (0.50.183 cut the text), measured
        // while drawing; the window height uses the same numbers, so a short list no longer scrolls.
        private float slotFieldHeight = 26f;
        private const int CustomSlotTipWindowId = 0x434650F;
        private const string CustomSlotNameControl = "CF custom slot name";
        private string customSlotTip;
        private Vector2 customSlotTipPoint;

        private static bool IsCustomTextureProperty(string property)
        {
            if (string.IsNullOrEmpty(property) || property.Length < 2 || property[0] != '_') return false;
            int index = Properties.IndexOf(property);
            return index < 0 || index >= FirstCustomTextureMode;
        }

        private static int RegisterCustomTextureMode(string property)
        {
            int existing = Properties.IndexOf(property);
            if (existing >= 0) return existing;
            int next = Properties.Count;
            Properties.Add(property);
            Modes.Add(property.Substring(1));
            return next;
        }

        private static string CustomTexturePropertyName(string entered)
        {
            string property = entered.Trim();
            if (!property.StartsWith("_", StringComparison.Ordinal)) property = "_" + property;
            if (property.Length < 2) throw new InvalidOperationException("Enter a texture slot name.");
            for (int i = 1; i < property.Length; i++)
                if (!char.IsLetterOrDigit(property[i]) && property[i] != '_')
                    throw new InvalidOperationException("Enter the shader property name exactly as it appears in Material Editor.");
            return property;
        }

        private static int CustomTextureMode(Material source, string entered)
        {
            string property = CustomTexturePropertyName(entered);
            string problem = CustomMultiSlotProblem(source, property);
            if (problem != null) throw new InvalidOperationException(problem);
            return RegisterCustomTextureMode(property);
        }

        private void ResetCustomSlotMenu()
        {
            customSlotOwner = null;
            customSlotMaterial = null;
            openedCustomSlots.Clear();
            slotListPurpose = SlotListPurpose.Closed;
            customGuideSlots.Clear();
            customTextureError = null;
            customTextureName = "";
            customSlotScroll = Vector2.zero;
            customSlotBounds = new Rect();
            customSlotTip = null;
        }

        // By Claude (0.50.183): the arrow stays at the end of the texture tabs, one line high like them,
        // silver while its list is open or a custom slot is painted, with the number of opened slots.
        // It always opens the pop-out: with no opened slots yet, the pop-out opens one by name.
        private void DrawCustomSlotButton(UiTheme theme, Material source)
        {
            if (customSlotOwner != target || customSlotMaterialIndex != slot || customSlotMaterial != source)
            {
                ResetCustomSlotMenu();
                customSlotOwner = target;
                customSlotMaterialIndex = slot;
                customSlotMaterial = source;
            }
            if (Event.current.type == EventType.Layout)
            {
                openedCustomSlots.Clear();
                if (Properties.Count > FirstCustomTextureMode)
                    foreach (var record in namedTextures.Values)
                    {
                        if (record.CleanupHidden || record.Edit.Renderer != target || record.Edit.Slot != slot) continue;
                        int id = Properties.IndexOf(record.Info.Property);
                        if (id >= FirstCustomTextureMode && !openedCustomSlots.Contains(id)) openedCustomSlots.Add(id);
                    }
                openedCustomSlots.Sort();
                RefreshCustomGuideSlots(source);
                if (slotListPurpose == SlotListPurpose.Guide && !showInspect) slotListPurpose = SlotListPurpose.Closed;
            }
            int count = openedCustomSlots.Count;
            bool lit = slotListPurpose == SlotListPurpose.Edit || mode >= FirstCustomTextureMode;
            var button = new GUIContent("▶", count == 0
                ? "Custom texture slots: textures of this material's shader that have no button of their own. Click to open one by its Material Editor name."
                : "Custom texture slots: " + count + " opened on this material. Click to choose one, or to open another by its Material Editor name.");
            // By Claude (0.50.184): with a count, the arrow moves left and the count sits beside it (not over it).
            GUIStyle style = count > 0 ? (lit ? theme.CustomSlotArrowCountedLit : theme.CustomSlotArrowCounted) : (lit ? theme.CustomSlotArrowLit : theme.CustomSlotArrow);
            if (GUILayout.Button(button, style, GUILayout.Width(count > 0 ? 42 : 32)))
                ToggleSlotList(SlotListPurpose.Edit);
            if (Event.current.type == EventType.Repaint)
            {
                Rect arrow = GUILayoutUtility.GetLastRect();
                customSlotTabY = SlotButtonScreenY();
                if (count > 0)
                {
                    string number = count > 9 ? "9+" : count.ToString();
                    float width = number.Length > 1 ? 17 : 13;
                    GUI.Label(new Rect(arrow.xMax - width - 4, arrow.y + Mathf.Round((arrow.height - 13) / 2), width, 13), number, theme.CustomSlotCount);
                }
            }
        }

        private void ToggleSlotList(SlotListPurpose purpose)
        {
            slotListPurpose = slotListPurpose == purpose ? SlotListPurpose.Closed : purpose;
            customSlotScroll = Vector2.zero;
            slotSearch = "";
            slotRows.Clear();
            customTextureName = "";
            customTextureError = null;
            customSlotTip = null;
        }

        // By Claude (0.50.183): the guide row's arrow, the same silver arrow at the height of the row.
        private void DrawCustomGuideButton(UiTheme theme)
        {
            var label = new GUIContent("▶", "Use another texture slot of this material as the guide: one opened before, or any slot by its Material Editor name. " +
                "The guide only shows it; nothing is added to your project.");
            float height = GUI.skin.button.CalcHeight(new GUIContent("Line mask"), 120f);
            if (GUILayout.Button(label, slotListPurpose == SlotListPurpose.Guide ? theme.CustomSlotArrowLit : theme.CustomSlotArrow,
                GUILayout.Width(32), GUILayout.Height(height)))
                ToggleSlotList(SlotListPurpose.Guide);
            if (Event.current.type == EventType.Repaint) guideSlotButtonY = SlotButtonScreenY();
        }

        private static float SlotButtonScreenY()
        {
            var tab = GUILayoutUtility.GetLastRect();
            var scale = GUI.matrix;
            try
            {
                // Unity 5.6 adds the scroll offset after scaling in GUIToScreenPoint.
                GUI.matrix = Matrix4x4.identity;
                return scale.MultiplyPoint3x4(GUIUtility.GUIToScreenPoint(tab.position)).y;
            }
            finally { GUI.matrix = scale; }
        }

        internal Rect CustomSlotDockBounds(Rect main)
        {
            if (slotListPurpose == SlotListPurpose.Closed || !InProjectWork || !target || Empty2DViewMessage != null) return new Rect();
            bool action = IsActionSlotList;
            Rect host = main;
            if (action)
            {
                if (!TryActionSlotHost(main, out host))
                {
                    slotListPurpose = SlotListPurpose.Closed;
                    return new Rect();
                }
            }
            else if (!targetSection || target != customSlotOwner || slot != customSlotMaterialIndex) return new Rect();
            bool guide = slotListPurpose == SlotListPurpose.Guide;
            if (guide && !showInspect) return new Rect();
            int count = action ? ActionSlotChoices.Count : guide ? customGuideSlots.Count : openedCustomSlots.Count;
            float anchor = action ? actionSlotY : guide ? guideSlotButtonY : customSlotTabY;
            Rect screen = new Rect(0, 0, Screen.width, Screen.height);
            float width = Mathf.Min(SlotPopoutWidth, screen.width);
            int rowsShown = Mathf.Max(1, Mathf.Min(VisibleSlotRows, slotSearch.Length > 0 ? Mathf.Max(count, slotRows.Count) : count));
            float height = Mathf.Min(SlotListTop() + SlotRowHeight * rowsShown + 4 + SlotFooterSize(), screen.height);
            customSlotObstacles[0] = checklistBounds;
            customSlotObstacles[1] = toolbarBounds;
            customSlotObstacles[2] = toolbarPopupBounds;
            customSlotObstacles[3] = floatingToolsBounds;
            customSlotObstacles[4] = floatingLayersBounds;
            customSlotObstacles[5] = ReferenceOverlay.InteractiveBounds;
            customSlotObstacles[6] = host == main ? new Rect() : main;
            Rect result;
            if (FormLightGuideMath.TryDock(screen, host, customSlotObstacles, width, height, 4, out result, anchor))
                return result;
            // A maximized main window leaves no exterior edge. Put the popup beside the tabs inside it.
            return new Rect(Mathf.Clamp(host.xMax - width - 8, 0, screen.width - width),
                Mathf.Clamp(anchor + 28, 0, screen.height - height), width, height);
        }

        // Edit status of an opened custom slot, for its row in the pop-out.
        private string CustomSlotStatus(int choice)
        {
            foreach (var record in namedTextures.Values)
            {
                if (record.CleanupHidden || record.Edit == null || record.Edit.Renderer != target || record.Edit.Slot != slot ||
                    record.Info.Property != Properties[choice]) continue;
                var opened = record.Edit.Document;
                if (opened == null || !opened.HasLayerPaint) return "no edits";
                int layers = opened.Layers.Count;
                return layers + (layers == 1 ? " layer" : " layers");
            }
            return "no edits";
        }

        // By Claude (0.50.183): the pop-out of either arrow. A silver header with a close button, the
        // material, a search field, the slots (fixed height, scrolls), then open or use a slot by name.
        internal void DrawCustomSlotWindow(UiTheme theme, bool interactionAllowed)
        {
            if (customSlotBounds.width <= 0 || slotListPurpose == SlotListPurpose.Closed) return;
            Rect bounds = customSlotBounds;
            bool guide = slotListPurpose == SlotListPurpose.Guide;
            GUI.Window(CustomSlotWindowId, bounds, delegate(int id)
            {
                bool before = GUI.enabled;
                GUI.enabled = before && interactionAllowed && !Busy && !gesture && !HasPendingConfirmation;
                try { DrawCustomSlotContents(theme, bounds, guide); }
                finally { GUI.enabled = before; }
                if (Event.current.type == EventType.Repaint)
                {
                    customSlotTip = UiExplanations.ReadyToolbarTip(new Rect(0, 0, bounds.width, bounds.height));
                    customSlotTipPoint = GUIUtility.GUIToScreenPoint(Event.current.mousePosition);
                }
            }, GUIContent.none, theme.CustomSlotWindow);
            if ((bounds.Overlaps(inputWindow) || bounds.Overlaps(floatingToolsBounds) || bounds.Overlaps(floatingLayersBounds)) && interactionAllowed && !HasPendingConfirmation) GUI.BringWindowToFront(CustomSlotWindowId);
            if (UiExplanations.Enabled && customSlotTip != null && slotListPurpose != SlotListPurpose.Closed)
                UiExplanations.DrawFloatingTip(CustomSlotTipWindowId, theme, customSlotTip, customSlotTipPoint);
        }

        // Pop-out layout, shared by the window size and the drawing.
        private float SlotListTop() { return SlotHeaderHeight + 4 + 18 + 4 + slotFieldHeight + 6; }
        private float SlotFooterSize() { return IsActionSlotList ? 4 : 1 + 4 + 18 + 3 + slotFieldHeight + 6 + (customTextureError != null ? 32 : 0); }

        private void DrawCustomSlotContents(UiTheme theme, Rect bounds, bool guide)
        {
            slotFieldHeight = Mathf.Ceil(Mathf.Max(22f, GUI.skin.textField.CalcHeight(new GUIContent("Hg"), 100f)));
            float w = bounds.width, fh = slotFieldHeight;
            GUI.Box(new Rect(0, 0, w, SlotHeaderHeight), GUIContent.none, theme.CustomSlotHeader);
            bool action = IsActionSlotList;
            string title = action ? (slotListPurpose == SlotListPurpose.Transfer ? "Choose destination texture" : "Match colors from")
                : guide ? "Choose guide texture" : "Custom texture slots";
            GUI.Label(new Rect(9, 0, w - 44, SlotHeaderHeight), new GUIContent(title,
                action ? "Choose an opened texture of this material." : guide ? "Texture slots of this material you can show as the guide." : "Texture slots of this material's shader that have no button of their own."), theme.CustomSlotTitle);
            if (GUI.Button(new Rect(w - 28, 3, 22, 18), new GUIContent("x", "Close this list."), theme.CustomSlotClose))
            { slotListPurpose = SlotListPurpose.Closed; return; }

            Material material = LookupOriginalMaskMaterial(target, slot);
            string materialName = material ? CleanMultiMaterialName(material.name) : "this material";
            bool groupColor = slotListPurpose == SlotListPurpose.ColorSource && PaintAcrossCheckedMeshes;
            var choices = action ? ActionSlotChoices : guide ? customGuideSlots : openedCustomSlots;
            float top = SlotHeaderHeight + 4;
            // By Claude (0.50.184): one short line (0.50.183's guide line was cut off); the rest is in its explanation.
            GUI.Label(new Rect(8, top, w - 16, 18), new GUIContent(groupColor ? "Opened on checked materials" : guide ? "Read from " + materialName : materialName + " · " + choices.Count + " opened", groupColor ? "Choose an exact slot name to sample on each checked material that has it." : guide ?
                "Read straight from " + materialName + ". A guide is only shown over the texture you paint; choosing one never opens it for editing or adds it to your project." :
                "The custom texture slots opened for editing on " + materialName + "."), theme.CustomSlotNote);
            top += 22;
            GUI.Label(new Rect(8, top + Mathf.Round((fh - 18) / 2), 48, 18), "Search", theme.CustomSlotNote);
            Rect searchRect = new Rect(58, top, w - 66, fh);
            string search = GUI.TextField(searchRect, slotSearch);
            GUI.Label(searchRect, new GUIContent("", action ? "Search the opened textures for this action." : 
                "Type what you remember of the name. Capital letters, spaces, word order and small typing slips don't matter. Slots of this material that aren't opened yet are found too."), GUIStyle.none);
            if (search != slotSearch) { slotSearch = search; customSlotScroll = Vector2.zero; }
            top = SlotListTop();
            // By Claude (0.50.291): a loose search, over the opened slots and every other texture slot of this material.
            FillSlotRows(choices, action, guide, material);

            Rect rows = new Rect(8, top, w - 16, Mathf.Max(0, bounds.height - top - 4 - SlotFooterSize()));
            int total = slotRows.Count;
            float fullHeight = total * SlotRowHeight;
            if (total == 0)
                GUI.Label(rows, slotSearch.Length > 0 ? "No matching slots." : guide ? "None used before. Use one by name below." :
                    "None opened yet. Open one by name below.", theme.CustomSlotNote);
            float rowWidth = rows.width - (fullHeight > rows.height + .5f ? GUI.skin.verticalScrollbar.fixedWidth + 4 : 0);
            customSlotScroll = GUI.BeginScrollView(rows, customSlotScroll, new Rect(0, 0, rowWidth, fullHeight));
            int selected = -1;
            string offer = null;
            bool takeOffer = false;
            for (int i = 0; i < total; i++)
            {
                int choice = slotRows[i].Choice;
                Rect row = new Rect(0, i * SlotRowHeight, rowWidth, SlotRowHeight - 3);
                if (choice < 0)
                {
                    string property = slotRows[i].Property;
                    if (GUI.Button(row, new GUIContent((guide ? "Use " : "Open ") + slotRows[i].Name, guide ?
                        "Show " + property + " of this material as the guide. Nothing is added to your project." :
                        "Open " + property + " of this material for painting."), theme.CustomSlotRow)) { offer = property; takeOffer = true; }
                    GUI.Label(row, rowWidth < 200 || slotRows[i].Name.Length > 16 ? "" : "on this material", theme.CustomSlotStatus);
                    continue;
                }
                bool current = action ? choice == (slotListPurpose == SlotListPurpose.Transfer ? customTransferMode : customColorMode) : guide ? Properties[choice] == guideProperty : choice == mode;
                string status = groupColor ? MultiColorScope(choice) : guide ? (openedCustomSlots.Contains(choice) ? "opened" : "used before") : CustomSlotStatus(choice);
                string hint = guide ? (current ? Modes[choice] + " is the current guide." : "Show " + Modes[choice] + " as the guide. It is read from the material; nothing is opened for editing.")
                    : (current ? "You are painting " + Modes[choice] + "." : "Paint " + Modes[choice] + " (" + status + ").");
                if (action) hint = slotListPurpose == SlotListPurpose.Transfer
                    ? "Send layers to " + Modes[choice] + " when you press Copy or Move."
                    : "Match colors from " + Modes[choice] + " while selecting on the current texture.";
                if (groupColor) hint = MultiColorScopeHint(choice);
                if (GUI.Button(row, new GUIContent(((guide || action) && current ? "✓ " : "") + Modes[choice], hint),
                    current ? theme.CustomSlotRowSelected : theme.CustomSlotRow)) selected = choice;
                GUI.Label(row, status, theme.CustomSlotStatus);
            }
            GUI.EndScrollView();
            if (takeOffer)
            {
                customTextureName = offer;
                OpenCustomSlotByName(guide, material);
                return;
            }
            if (selected >= 0)
            {
                if (action) { ChooseActionSlot(selected); return; }
                slotListPurpose = SlotListPurpose.Closed;
                if (guide) { guideProperty = Properties[selected]; guideShown = true; }
                else Attempt(delegate { ChangeViewedTexture(target, slot,
                    CustomTextureMode(LookupOriginalMaskMaterial(target, slot), Properties[selected]), fromTextureTab:true); });
                return;
            }

            if (action) return;
            float foot = bounds.height - SlotFooterSize();
            GUI.Box(new Rect(8, foot + 1, w - 16, 1), GUIContent.none, theme.CustomSlotRule);
            GUI.Label(new Rect(8, foot + 5, w - 16, 18), guide ? "Use a slot by its Material Editor name" : "Open a slot by its Material Editor name", theme.CustomSlotNote);
            bool submit = Event.current.type == EventType.KeyDown && (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter) &&
                GUI.GetNameOfFocusedControl() == CustomSlotNameControl;
            if (submit) Event.current.Use();
            Rect nameRect = new Rect(8, foot + 26, w - 74, fh);
            GUI.SetNextControlName(CustomSlotNameControl);
            string entered = GUI.TextField(nameRect, customTextureName);
            GUI.Label(nameRect, new GUIContent("", "The name Material Editor shows, for example _HeightTex. Part of it is enough when only one slot fits. " +
                "Enter also " + (guide ? "uses" : "opens") + " it."), GUIStyle.none);
            if (entered != customTextureName) { customTextureName = entered; customTextureError = null; }
            if (GUI.Button(new Rect(w - 62, foot + 26, 54, fh), new GUIContent(guide ? "Use" : "Open", guide ?
                "Show this slot of the material as the guide. Nothing is added to your project." :
                "Open this slot of the material for painting. A slot with no image starts as a blank white one."), theme.CustomSlotButton) || submit)
                OpenCustomSlotByName(guide, material);
            if (customTextureError != null)
                GUI.Label(new Rect(8, foot + 26 + fh + 4, w - 16, 30), customTextureError, theme.CustomSlotError);
        }

        // By Claude (0.50.291): the custom texture slots this material has, opened or not.
        private List<string> MaterialSlots(Material material)
        {
            string shader = ShaderName(material);
            var listed = ShaderSlotNames.For(shader);
            int known = listed.Count * 100 + CustomSlotNames.All.Count;
            if (materialSlotsOf == material && materialSlotsShader == shader && materialSlotsKnown == known) return materialSlots;
            materialSlotsOf = material; materialSlotsShader = shader; materialSlotsKnown = known;
            materialSlots.Clear();
            if (!material) return materialSlots;
            foreach (string property in listed) AddMaterialSlot(material, property);
            foreach (string property in CustomSlotNames.All) AddMaterialSlot(material, property);
            return materialSlots;
        }

        private void AddMaterialSlot(Material material, string property)
        {
            int known = Properties.IndexOf(property);
            if ((known >= 0 && known < FirstCustomTextureMode) || materialSlots.Contains(property) || !CustomSlotNames.Valid(property) || !material.HasProperty(property)) return;
            materialSlots.Add(property);
        }

        private void FillSlotRows(List<int> choices, bool action, bool guide, Material material)
        {
            slotRows.Clear();
            foreach (int choice in choices) slotRows.Add(new SlotRow { Choice = choice, Property = Properties[choice] });
            string typed = slotSearch.Trim();
            if (typed.Length == 0) return;
            if (!action && material)
            {
                foreach (string property in MaterialSlots(material)) OfferSlotRow(property, guide, material);
                // A name nobody knows yet, typed in full.
                OfferSlotRow("_" + typed.TrimStart('_'), guide, material);
            }
            var ranked = SlotSearch.Rank(slotRows, delegate (SlotRow row) { return row.Choice >= 0 ? Modes[row.Choice] : row.Name; }, typed);
            slotRows.Clear(); slotRows.AddRange(ranked);
        }

        private void OfferSlotRow(string property, bool guide, Material material)
        {
            foreach (var row in slotRows) if (row.Property == property) return;
            if (!CustomSlotNames.Valid(property) || !material.HasProperty(property)) return;
            int known = Properties.IndexOf(property);
            if (known >= 0 && known < FirstCustomTextureMode) return;
            if (guide && (document == null || !CustomGuideCandidate(material, property, true))) return;
            slotRows.Add(new SlotRow { Choice = -1, Property = property });
        }

        // By Claude (0.50.183): Open (paint it, as before) or Use (guide only, read from the material).
        private void OpenCustomSlotByName(bool guide, Material material)
        {
            try
            {
                // By Claude (0.50.291): the name box is as forgiving as the search, as long as only one slot can be meant.
                string property = SlotSearch.Resolve(MaterialSlots(material), customTextureName, nearSlots);
                if (property == null)
                {
                    string typed = "_" + customTextureName.Trim().TrimStart('_');
                    if (nearSlots.Count > 0 && (!CustomSlotNames.Valid(typed) || !material || !material.HasProperty(typed)))
                        throw new InvalidOperationException("Which one? " + string.Join(", ", nearSlots.ConvertAll(n => n.Substring(1)).ToArray()));
                    property = CustomTexturePropertyName(customTextureName);
                }
                if (guide)
                {
                    if (document != null && property == document.Property)
                        throw new InvalidOperationException("That's the texture you're painting. Choose another slot as the guide.");
                    if (!material || !material.HasProperty(property)) throw new InvalidOperationException("This material has no " + property + " slot.");
                    if (Array.IndexOf(GuideProperties, property) < 0)
                    {
                        CustomTextureMode(material, property);
                        if (!AssignedPaintTexture(material, property)) // By Claude (0.50.275): painting can start on an empty slot, a guide needs an image
                            throw new InvalidOperationException("No image assigned to " + property + ".");
                        if (document != null && (UsesHairGlossShaderMapping(material, document.Property) || UsesHairGlossShaderMapping(material, property)))
                            throw new InvalidOperationException(property + " uses a different layout from the texture you're painting.");
                        CustomSlotNames.Remember(property);
                    }
                    guideProperty = property;
                    guideShown = true;
                }
                else
                {
                    int next = CustomTextureMode(material, property);
                    CustomSlotNames.Remember(property);
                    Attempt(delegate { ChangeViewedTexture(target, slot, next, fromTextureTab:true); });
                }
                customTextureError = null;
                customTextureName = "";
                slotListPurpose = SlotListPurpose.Closed;
            }
            catch (InvalidOperationException ex) { customTextureError = ex.Message; }
        }

        // By Claude (0.50.183): opening a slot by name moved into the pop-out; nothing is drawn under the tabs.
        private int DrawCustomTextureSlot(UiTheme theme, Material source, int next)
        {
            return next;
        }
    }
}
