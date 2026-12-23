using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.290): "Create starting template" in the 2D view of an empty texture slot (user request;
    // the flow and the words were agreed with the user on mock-ups). Painting on the usual canvas right away
    // keeps working; the button under the "No texture" label opens the options for that one texture.
    internal sealed partial class TexturePaintingPanel
    {
        private const string CreateStartText = "Create starting template", ChangeStartText = "Change starting template";
        private StartingTemplateForm startForm;
        private TexturePaintDocument startDocument;
        private readonly ColorWheelPicker startPicker = new ColorWheelPicker();
        private readonly ColorWheelPicker.HostClip startPickerHost = new ColorWheelPicker.HostClip();
        private Rect startWindow = new Rect(-1, -1, 580, 560);
        private Vector2 startScroll;
        private float startContent = 500;
        private int startChoice; // 1 Create, 2 Cancel: carried out after the window was drawn
        private int startButtonControl;
        private bool startButtonPressed;

        // ---- what an empty slot starts with ----

        private static string ShaderName(Material material) { return material && material.shader ? material.shader.name : ""; }

        private static byte[] UnassignedStart(string property, Material material, out int width, out int height)
        {
            var start = StartingTemplates.Start(ShaderName(material), property);
            width = start.Width; height = start.Height;
            return StartingTemplate.Eligible(property) ? start.Pixels() : CreateUnassignedTextureBase(property, width, height);
        }

        private static void UnassignedStartSize(string property, Material material, out int width, out int height)
        {
            var start = StartingTemplates.Start(ShaderName(material), property);
            width = start.Width; height = start.Height;
        }

        // ---- the button under the label ----

        private bool StartButtonShown { get { return document != null && StartingTemplate.Eligible(document.Property) && document.HasNoPaint && document.Companion == null; } }

        private bool UsesStartingTemplate
        { get { return StartButtonShown && !document.StartsAs(StartingTemplate.Usual(document.Property)); } }

        private bool CanPressStartButton(Event e)
        {
            return GUI.enabled && !Busy && !gesture && !finishStroke && !e.alt && !picker.IsOpen && !HasPendingConfirmation && !UvEditing && !Placing && !makerFraming &&
                !MirrorPositioning && !BakeDecisionPending && !InspectionPanning && pathDragKind == 0 && !multiHistory.IsOpen;
        }

        // Before anything else in the 2D view sees the click. True while the pointer is on the button.
        private bool HandleStartButton(Rect viewport, Rect image, Event e)
        {
            startButtonControl = GUIUtility.GetControlID(0x43465354, FocusType.Passive);
            bool held = GUIUtility.hotControl == startButtonControl;
            if (!held) startButtonPressed = false;
            if (e.type == EventType.Layout) return false;
            if (!ShownSlotHasNoImage()) { if (held) GUIUtility.hotControl = 0; return false; }
            Rect box, button;
            if (!NoTexturePlace(viewport, image, out box, out button) || button.width <= 0) { if (held) GUIUtility.hotControl = 0; return false; }
            bool over = viewport.Contains(e.mousePosition) && button.Contains(e.mousePosition);
            if (held && e.rawType == EventType.MouseUp && e.button == 0)
            {
                GUIUtility.hotControl = 0; startButtonPressed = false;
                if (over && CanPressStartButton(e)) OpenStartingTemplate();
                if (e.type == EventType.MouseUp) e.Use();
            }
            else if (held && e.type == EventType.MouseDrag) e.Use();
            else if (!held && over && e.type == EventType.MouseDown && e.button == 0 && GUIUtility.hotControl == 0 && CanPressStartButton(e))
            { GUIUtility.hotControl = startButtonControl; GUIUtility.keyboardControl = 0; startButtonPressed = true; e.Use(); }
            return over && (held || CanPressStartButton(e));
        }

        private static readonly GUIContent startButtonContent = new GUIContent();

        private void DrawStartButton(Rect button, UiTheme theme, Event e)
        {
            startButtonContent.text = UsesStartingTemplate ? ChangeStartText : CreateStartText;
            bool over = button.Contains(e.mousePosition) && CanPressStartButton(e);
            theme.SubTabSelected.Draw(button, startButtonContent, over, over && startButtonPressed, false, false);
            if (OptionHighlight.On) OptionHighlight.Seen("Create starting template", button);
            UiExplanations.HintRect(button, "Choose the size, color and opacity this texture starts with. The plugin can use it for the same slot next time.", true);
        }

        // ---- the window ----

        internal bool StartingTemplateOpen { get { return startForm != null; } }

        private void OpenStartingTemplate()
        {
            if (!StartButtonShown) return;
            string shader = ShaderName(LookupOriginalMaskMaterial(target, slot));
            startForm = new StartingTemplateForm { Property = document.Property, Shader = shader, Slot = mode >= 0 && mode < Modes.Count ? Modes[mode] : document.Property.TrimStart('_') };
            startDocument = document;
            Color32 color;
            startForm.TakeSize(document.Width, document.Height);
            startForm.TakeColor(document.StartColor(out color) ? color : StartingTemplate.Usual(document.Property).Color);
            ColorPreferences.Set(StartColorId, startForm.Color);
            startChoice = 0; startScroll = Vector2.zero;
            startWindow.x = (Screen.width - startWindow.width) * .5f; startWindow.y = -1;
            TakeVisiblePromptInput();
        }

        private const string StartColorId = "starting-template";

        private void CloseStartingTemplate()
        {
            if (startForm == null) return;
            startForm = null; startDocument = null; startChoice = 0; startPicker.Close();
            GUIUtility.keyboardControl = 0; CameraInputGuard.Release(this);
        }

        private void DrawStartingTemplateWindow(UiTheme theme, bool explanations)
        {
            // Another texture is shown, or this one was painted or got an image meanwhile.
            if (startChoice == 0 && (document != startDocument || !StartButtonShown || !ShownSlotHasNoImage())) { CloseStartingTemplate(); return; }
            ShowStartingTemplateWindow(theme, explanations);
            if (startChoice == 0) return;
            int choice = startChoice; var form = startForm; var opened = startDocument;
            startChoice = 0;
            if (choice == 2) { CloseStartingTemplate(); return; }
            var template = form.Read();
            if (template == null) return;
            CloseStartingTemplate();
            Attempt(delegate { UseStartingTemplate(opened, form, template); });
        }

        private void ShowStartingTemplateWindow(UiTheme theme, bool explanations)
        {
            startWindow.width = Mathf.Min(580, Screen.width - 20);
            startWindow.height = Mathf.Min(startContent + 30, Screen.height - 20);
            if (startWindow.y < 0) startWindow.y = (Screen.height - startWindow.height) * .5f;
            startWindow.x = Mathf.Clamp(startWindow.x, 10, Mathf.Max(10, Screen.width - startWindow.width - 10));
            startWindow.y = Mathf.Clamp(startWindow.y, 10, Mathf.Max(10, Screen.height - startWindow.height - 10));
            startWindow = GUI.ModalWindow(0x4346511, startWindow, delegate (int id)
            {
                if (startForm == null) return;
                var bounds = new Rect(0, 0, startWindow.width, startWindow.height);
                UiExplanations.BeginFrame(explanations, false, 5, bounds, 1);
                using (new ColorWheelPicker.HostScope(startPickerHost))
                {
                    startScroll = GUILayout.BeginScrollView(startScroll);
                    GUILayout.BeginVertical();
                    DrawStartingTemplateForm(theme, startForm);
                    GUILayout.EndVertical();
                    if (Event.current.type == EventType.Repaint) startContent = GUILayoutUtility.GetLastRect().height + 8f;
                    GUILayout.EndScrollView();
                    ColorWheelPicker.SetHostClip(GUILayoutUtility.GetLastRect());
                }
                UiExplanations.DrawPopup(bounds, theme, 1);
                if (GUIUtility.keyboardControl == 0 && CancelKey.Pressed(Event.current)) startChoice = 2;
                GUI.DragWindow(new Rect(0, 0, startWindow.width, 22));
            }, "Create a new starting template for " + startForm.Slot, theme.StartTemplateWindow);
            GUI.BringWindowToFront(0x4346511);
        }

        private static readonly int[] StartSizes = { 512, 1024, 2048, 4096 };

        // By Claude (0.50.291): cards with a colored edge and bold titles like Paint tools, and a picture of the result (user request).
        private void DrawStartingTemplateForm(UiTheme theme, StartingTemplateForm form)
        {
            theme.PrepareToolStyles(); theme.PrepareSlotStyles(); theme.PreparePathStyles();
            Color accent = UiTheme.TextureViewColor;
            GUIStyle title = theme.ToolTitle(accent);

            GUILayout.BeginHorizontal(theme.ToolCard(1, accent));
            Rect picture = GUILayoutUtility.GetRect(92, 92, GUILayout.Width(92), GUILayout.Height(92));
            if (Event.current.type == EventType.Repaint) DrawStartPicture(picture, theme, form);
            GUILayout.Space(10);
            GUILayout.BeginVertical();
            GUILayout.Space(16);
            GUILayout.Label(form.Slot, title);
            GUILayout.Label(form.Summary, theme.MeshDetail);
            GUILayout.Label(form.ShapeNote ?? " ", theme.MeshDetail);
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();

            GUILayout.BeginVertical(theme.ToolCard(0, accent));
            GUILayout.Label("Start from", title);
            GUILayout.BeginHorizontal();
            foreach (var start in StartingTemplateForm.BuiltIn)
                if (StartChoice(theme, start, form.Reads(start, false), "Change only the color. The size stays as it is.")) form.TakeColor(start.Color);
            GUILayout.EndHorizontal();
            StartingTemplate deleted = null;
            foreach (var start in StartingTemplates.Saved)
            {
                GUILayout.BeginHorizontal();
                if (StartChoice(theme, start, form.Reads(start, true), "Use this template's color, opacity and size: " + start.Describe() + ".")) form.Take(start);
                if (GUILayout.Button(new GUIContent(theme.SlotTrash, "Delete this template. Textures made with it are kept."), theme.DangerWrappedButton, GUILayout.Width(32), GUILayout.Height(26))) deleted = start;
                GUILayout.EndHorizontal();
            }
            if (deleted != null) StartingTemplates.Delete(deleted);
            GUILayout.EndVertical();

            GUILayout.BeginVertical(theme.ToolCard(0, accent));
            GUILayout.Label("Size", title);
            GUILayout.BeginHorizontal();
            foreach (int side in StartSizes)
                if (GUILayout.Button(new GUIContent(side.ToString(), "Make it square: " + side + " × " + side + " pixels."), form.IsSquare(side) ? theme.SubTabSelected : theme.SubTab, GUILayout.Height(28)))
                { form.TakeSize(side, side); GUIUtility.keyboardControl = 0; }
            GUILayout.EndHorizontal();
            GUILayout.Space(3);
            GUILayout.BeginHorizontal();
            string typed = StartNumber("Width", form.WidthText, "px", "How wide the texture is, from 1 to 4096 pixels.");
            if (typed != form.WidthText) form.TypeWidth(typed);
            GUILayout.Space(14);
            typed = StartNumber("Height", form.HeightText, "px", "How tall the texture is, from 1 to 4096 pixels.");
            if (typed != form.HeightText) form.TypeHeight(typed);
            GUILayout.Space(14);
            bool keep = GUILayout.Toggle(form.Keep, new GUIContent("Keep proportions", "Change width and height together. Turn this off to type any shape."));
            if (keep != form.Keep) form.SetKeep(keep);
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();

            GUILayout.BeginVertical(theme.ToolCard(0, accent));
            Color32 before = form.Color, chosen = startPicker.Draw(StartColorId, "Color", form.Color, theme, "Starting template", false, "The color the whole texture starts with. Click to open the color wheel, or to type exact RGB or HEX numbers.");
            if (chosen.r != before.r || chosen.g != before.g || chosen.b != before.b) form.Color = new Color32(chosen.r, chosen.g, chosen.b, 255);
            GUILayout.BeginHorizontal();
            typed = StartNumber("Opacity", form.OpacityText, "%", "100% is solid, 0% is fully transparent. Type a number or drag the slider.");
            if (typed != form.OpacityText) form.TypeOpacity(typed);
            GUILayout.Space(10);
            int dragged = Mathf.RoundToInt(PaintSliderTrack(form.Opacity, 0f, 100f, theme));
            if (dragged != form.Opacity) { form.SetOpacity(dragged); GUIUtility.keyboardControl = 0; }
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();

            GUILayout.Space(2);
            form.Remember = GUILayout.Toggle(form.Remember, new GUIContent("Use this instead of " + StartingTemplate.UsualName(form.Property) + " for every empty " + form.Slot,
                "The plugin remembers it for this slot of this shader, also in other projects. Turn it off to use the template only now; the next empty one starts " + StartingTemplate.UsualName(form.Property) + " again."));
            if (form.Error != null)
            {
                Color text = GUI.contentColor;
                GUI.contentColor = new Color(1f, .62f, .62f, 1f);
                GUILayout.Label(form.Error, theme.MeshDetail);
                GUI.contentColor = text;
            }
            GUILayout.Space(4);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent("Create", "Start this texture with these settings. Undo brings the canvas before it back."), theme.PendingWrappedButton, GUILayout.Height(30)) && form.Read() != null) startChoice = 1;
            if (GUILayout.Button(new GUIContent("Cancel", "Close this window and change nothing."), theme.WrappedButton, GUILayout.Height(30))) startChoice = 2;
            if (GUILayout.Button(new GUIContent("Save for other textures…", "Keep this color, opacity and size under Start from, with a name, to use it on any empty texture."), theme.WrappedButton, GUILayout.Height(30)) && form.Read() != null)
            { form.Naming = !form.Naming; GUIUtility.keyboardControl = 0; }
            GUILayout.EndHorizontal();
            if (!form.Naming) return;
            GUILayout.BeginHorizontal(theme.ToolCard(1, accent));
            GUILayout.Label(new GUIContent("Template name", "For example: Displacement gray"), GUILayout.ExpandWidth(false));
            string name = GUILayout.TextField(form.NameText, StartingTemplate.NameLength, GUILayout.MinWidth(120));
            if (name != form.NameText) { form.NameText = name; form.Error = null; }
            if (GUILayout.Button(new GUIContent("Save", "Add it under Start from."), theme.WrappedButton, GUILayout.Width(80)))
            {
                var template = form.Read();
                if (template != null)
                {
                    form.Error = StartingTemplates.Save(form.NameText, template);
                    if (form.Error == null) { form.Naming = false; form.NameText = ""; GUIUtility.keyboardControl = 0; }
                }
            }
            GUILayout.EndHorizontal();
        }

        // The canvas in its shape, color and opacity.
        private static void DrawStartPicture(Rect area, UiTheme theme, StartingTemplateForm form)
        {
            Color old = GUI.color;
            GUI.color = new Color(.03f, .045f, .07f, 1f); GUI.DrawTexture(area, Texture2D.whiteTexture);
            float shape = form.Shape, room = area.width - 8f;
            float width = shape >= 1 ? room : Mathf.Max(3f, room * shape), height = shape >= 1 ? Mathf.Max(3f, room / shape) : room;
            Rect inside = new Rect(Mathf.Round(area.center.x - width * .5f), Mathf.Round(area.center.y - height * .5f), Mathf.Round(width), Mathf.Round(height));
            GUI.color = new Color(.38f, .47f, .6f, 1f); GUI.DrawTexture(new Rect(inside.x - 1, inside.y - 1, inside.width + 2, inside.height + 2), Texture2D.whiteTexture);
            GUI.color = Color.white; GUI.DrawTextureWithTexCoords(inside, theme.LayerChecker, new Rect(0, 0, inside.width / 12f, inside.height / 12f));
            Color color = form.Color; color.a = form.Opacity / 100f;
            GUI.color = color; GUI.DrawTexture(inside, Texture2D.whiteTexture);
            GUI.color = old;
        }

        private static string StartNumber(string label, string text, string unit, string hint)
        {
            GUILayout.Label(new GUIContent(label, hint), GUILayout.ExpandWidth(false));
            string typed = GUILayout.TextField(text, unit == "%" ? 3 : 4, GUILayout.Width(52));
            GUILayout.Label(unit, GUILayout.ExpandWidth(false));
            return typed;
        }

        private bool StartChoice(UiTheme theme, StartingTemplate start, bool on, string hint)
        {
            bool clicked = GUILayout.Button(new GUIContent("       " + start.Name, hint), on ? theme.PathRowOn : theme.PathRow, GUILayout.MinWidth(60), GUILayout.Height(26));
            if (Event.current.type == EventType.Repaint)
            {
                Rect row = GUILayoutUtility.GetLastRect(), swatch = new Rect(row.x + 8, row.y + 6, 14, 14);
                Color old = GUI.color;
                GUI.color = new Color(.83f, .83f, .83f, 1); GUI.DrawTexture(swatch, Texture2D.whiteTexture);
                GUI.color = new Color(.6f, .6f, .6f, 1);
                GUI.DrawTexture(new Rect(swatch.x, swatch.y, 7, 7), Texture2D.whiteTexture); GUI.DrawTexture(new Rect(swatch.x + 7, swatch.y + 7, 7, 7), Texture2D.whiteTexture);
                GUI.color = start.Color; GUI.DrawTexture(swatch, Texture2D.whiteTexture);
                GUI.color = old;
            }
            if (clicked) GUIUtility.keyboardControl = 0;
            return clicked;
        }

        // ---- carrying it out ----

        private void UseStartingTemplate(TexturePaintDocument opened, StartingTemplateForm form, StartingTemplate template)
        {
            if (document == null || document != opened || !StartButtonShown || !ShownSlotHasNoImage()) { Message("The texture changed meanwhile, so nothing was created."); return; }
            if (Busy || gesture || multiHistory.IsOpen) throw new InvalidOperationException("Let the current stroke finish first.");
            var others = form.Remember ? SameEmptySlots(opened, form) : new List<TexturePaintDocument>();
            long growth = StartGrowth(opened, template);
            foreach (var other in others) growth += StartGrowth(other, template);
            if (growth > 0 && WorkspaceBytes(true) + growth > WorkspacePixelBudget)
                throw new InvalidOperationException("This size exceeds the painting workspace limit. Choose a smaller size, or save and close another texture edit first.");
            if (!opened.StartsAs(template)) opened.StartFrom(template);
            foreach (var other in others) if (!other.StartsAs(template)) other.StartFrom(template);
            StartingTemplates.Remember(form.Shader, form.Property, form.Remember ? template : null);
            RefreshResizedPreviews();
            Message(form.Slot + " starts with " + template.Describe() + "." + (form.Remember ? " Every empty " + form.Slot + " starts like this from now on." : "") +
                (others.Count == 0 ? "" : " " + others.Count + (others.Count == 1 ? " other open one was" : " other open ones were") + " changed too."));
        }

        private static long StartGrowth(TexturePaintDocument doc, StartingTemplate template)
        { return 8L * ((long)template.Width * template.Height - (long)doc.Width * doc.Height); }

        // Open edits of the same empty slot that nobody has touched yet.
        private List<TexturePaintDocument> SameEmptySlots(TexturePaintDocument except, StartingTemplateForm form)
        {
            var found = new List<TexturePaintDocument>();
            var usual = StartingTemplate.Usual(form.Property);
            var before = StartingTemplates.Start(form.Shader, form.Property);
            foreach (var entry in documents.Values)
            {
                var doc = entry.Document;
                if (doc == null || doc == except || found.Contains(doc) || doc.Property != form.Property || !entry.Renderer || doc.Companion != null || doc.InStroke || !doc.HasNoPaint) continue;
                if (!doc.StartsAs(usual) && !doc.StartsAs(before)) continue;
                if (ShaderName(LookupOriginalMaskMaterial(entry.Renderer, entry.Slot)) != form.Shader || !SlotHasNoImage(doc, entry.Renderer, entry.Slot)) continue;
                found.Add(doc);
            }
            return found;
        }
    }
}
