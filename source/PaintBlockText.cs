using System.Collections.Generic;
using BepInEx.Configuration;

namespace ClothingFitPreview
{
    // By Claude (0.50.278): the words beside the blocked-painting icons. One thing to fix at a time:
    // what is in the way, then what to do about it. Text only, so it can be checked outside the game.
    internal struct PaintBlock
    {
        internal string Title, Fix;
        internal bool AtPointer; // true when the reason is the mesh under the pointer
        internal bool Warning;   // By Claude (0.50.279): the paint lands, but can't be seen
        internal bool Outside;   // outside the area that may be painted: it has its own icon
        internal bool Found { get { return Title != null; } }
        private static PaintBlock Say(string title, string fix) { return new PaintBlock { Title = title, Fix = fix }; }

        internal static PaintBlock EditingOff { get { return Say("Editing is off.", "Click Turn editing on."); } }
        internal static PaintBlock Reloading { get { return Say("The character is loading.", "Wait a moment."); } }
        internal static PaintBlock Preparing { get { return Say("The model is being prepared.", "Wait a moment."); } }
        internal static PaintBlock Working { get { return Say("Still working on the last change.", "Wait a moment."); } }
        internal static PaintBlock Bake { get { return Say("A bake is waiting for you.", "Choose Keep as layer or Discard in Bake effects."); } }
        internal static PaintBlock CloneOnMask { get { return Say("Clone can't be used on a mask.", "Set Paint on back to Layer, or choose Paint or Eraser."); } }
        internal static PaintBlock EmptyColorSelection { get { return Say("The color selection is empty.", "Pick a color or clear the color selection."); } }
        internal static PaintBlock NotChecked { get { return Say("The texture in the 2D view isn't checked.", "Check it in Painting targets."); } }
        internal static PaintBlock TargetLost { get { return Say("The painting target is no longer available.", "Choose it again in Painting targets."); } }
        internal static PaintBlock Changed(string notice) { return Say("The material changed.", string.IsNullOrEmpty(notice) ? "Choose the texture again in Painting targets." : notice); }
        internal static PaintBlock MissingUvs(string notice) { return Say("This mesh can't show hair gloss.", notice); }

        internal static PaintBlock Hidden(string mesh)
        { return mesh == null ? Say("All the checked meshes are hidden.", "Show one of them to paint.") : Say(Capital(mesh) + " is hidden.", "Show it to paint."); }

        internal static PaintBlock Tiled(string mesh)
        { return Say("The texture repeats across " + (mesh ?? "this mesh") + ".", "Paint it in the 2D view."); }

        // mesh: null while one texture is painted. more: how many other checked meshes have the same problem.
        internal static PaintBlock Layer(string layer, string mesh, int more, bool hidden, bool ownerOfMask)
        {
            string state = hidden ? "hidden" : "locked";
            string remedy = hidden ? "Turn on its eye in Layers" : "Unlock it in Layers";
            if (more > 0)
                return Say("Layers are " + state + " on " + mesh + " and " + more + (more == 1 ? " more mesh." : " more meshes."),
                    (hidden ? "Turn on their eyes in Layers" : "Unlock them in Layers") + ", or uncheck those meshes.");
            return Say("Layer \"" + Short(layer) + "\"" + (mesh == null ? "" : " on " + mesh) + " is " + state + ".",
                remedy + (ownerOfMask ? " to paint its mask" : "") + (mesh == null ? "." : ", or uncheck " + mesh + "."));
        }

        internal static PaintBlock MixedMasks(string mesh, bool paintingMask)
        {
            return Say(Capital(mesh) + " is set to paint on its " + (paintingMask ? "layer" : "mask") + ", not its " + (paintingMask ? "mask" : "layer") + ".",
                "Set Paint on to " + (paintingMask ? "Mask" : "Layer") + " for every checked texture.");
        }

        internal static PaintBlock Covered(string cover, string painted, bool multi)
        {
            PaintBlock block = Say("Covered by " + cover + ".", multi ? "Check it in Painting targets, hide it, or turn the camera." :
                "Hide it or turn the camera to reach " + painted + ".");
            block.AtPointer = true;
            return block;
        }

        internal static PaintBlock OtherMesh(string mesh, string painted, bool multi)
        {
            PaintBlock block = multi ? Say(Capital(mesh) + " isn't checked.", "Check it in Painting targets to paint it.") :
                Say("You're painting " + painted + ", not " + mesh + ".", "Choose " + mesh + " in Painting targets to paint it.");
            block.AtPointer = true;
            return block;
        }

        // ---- By Claude (0.50.279): clicks that used to do nothing without a word.
        private static PaintBlock Area(string title, string fix) { PaintBlock block = Say(title, fix); block.AtPointer = block.Outside = true; return block; }
        internal static PaintBlock OutsideSelection { get { return Area("Outside the selected area.", "Paint inside it, or click Clear all selections."); } }
        internal static PaintBlock NoAreaOn(string mesh)
        { return Area(Capital(mesh) + " has no selected area, but another checked mesh does.", "Select an area here too, or click Clear all selections."); }
        internal static PaintBlock OutsideLimit(bool inside)
        {
            return inside ? Area("Paint limit is set to Inside UV.", "Paint on a UV island, or set Paint limit to everywhere.") :
                Area("Paint limit is set to Outside UV.", "Paint between the UV islands, or set Paint limit to everywhere.");
        }
        internal static PaintBlock NothingSelected { get { return Say("There is no selected area to erase.", "Add one with Paint selection first."); } }
        internal static PaintBlock ZeroStrength(string name) { return Say(name + " is 0%.", "Raise it in Paint tools."); }
        internal static PaintBlock NeedsGpu { get { return Say("Lines, shapes and fills need GPU painting.", "Set Painting engine to GPU, or choose Freehand."); } }
        internal static PaintBlock BucketRelief { get { return Say("Bucket can't paint relief.", "Choose a stroke or a shape."); } }
        internal static PaintBlock CloneOffScreen { get { return Say("The clone source is not on screen.", "Turn the camera until you see it, or Ctrl + click a new spot."); } }
        internal static PaintBlock PreparingChecked { get { return Say("The checked meshes are being prepared.", "Wait a moment."); } }
        internal static PaintBlock NotAcrossMeshes(string texture) { return Say(texture + " can't be painted across meshes.", "Paint it in the 2D view, or turn off Paint across multiple meshes."); }
        internal static PaintBlock PathClosed { get { return Say("This path is closed.", "Drag its points and diamonds, or use New path to draw another one."); } }
        internal static PaintBlock PathTooFar
        { get { PaintBlock block = Say("Too far around the surface from the last point.", "Add points in between to follow it."); block.AtPointer = true; return block; } }

        private static string On(string layer, string mesh) { return "\"" + Short(layer) + "\"" + (mesh == null ? "" : " on " + mesh); }
        internal static PaintBlock LockedShape(string layer, string mesh)
        { return Say("Lock transparency is on for layer " + On(layer, mesh) + ".", "Turn it off in Layers to erase."); }
        internal static PaintBlock LockedEmpty(string layer, string mesh)
        { return Say("Lock transparency is on, and layer " + On(layer, mesh) + " is empty.", "Turn it off in Layers to add paint."); }
        internal static PaintBlock BaseUntouched(string mesh)
        { return Say("The Base texture layer" + (mesh == null ? "" : " on " + mesh) + " has no changes to erase.", "Erasing there brings back the original image."); }
        // action: 0 erase, 1 smear, 2 blur.
        internal static PaintBlock NothingThere(int action, string layer, string mesh, bool mask)
        {
            if (mask) return Say("The mask" + (mesh == null ? "" : " on " + mesh) + " is empty.", "This tool has nothing to change on it yet.");
            return Say("There's nothing to " + (action == 0 ? "erase" : action == 1 ? "smear" : "blur") + " on layer " + On(layer, mesh) + ".",
                "The base texture is protected. Choose the layer that has the paint.");
        }

        private static PaintBlock Unsee(string title, string fix) { PaintBlock block = Say(title, fix); block.Warning = true; return block; }
        internal static PaintBlock PreviewOff { get { return Unsee("Preview while editing is off.", "Turn it on to see your paint on the model."); } }
        // why: 0 hidden layer (while painting its mask), 1 zero opacity, 2 an inverted mask hides it all, 3 clipped to nothing.
        internal static PaintBlock Unseen(int why, string layer, string mesh)
        {
            string name = "Layer " + On(layer, mesh);
            return why == 0 ? Unsee(name + " is hidden.", "You won't see changes to its mask. Turn on its eye in Layers.") :
                why == 1 ? Unsee(name + " is at 0% opacity.", "You won't see this paint until you raise it in Layers.") :
                why == 2 ? Unsee("The mask hides all of layer " + On(layer, mesh) + ".", "You won't see this paint until you change the mask.") :
                Unsee(name + " is clipped to a layer that shows nothing.", "You won't see this paint. Turn off Clip to layer below, or paint the layer under it.");
        }

        // By Claude (0.50.282): a mesh that looks see-through but still stops the brush.
        // visible: how much of it shows under the pointer. limit: below this the brush passes; 0 when its shader is not understood.
        internal static PaintBlock SeeThroughCover(string cover, string painted, float visible, float limit, string shader)
        {
            string hide = painted == null ? "Hide it or turn the camera." : "Hide it or turn the camera to reach " + painted + ".";
            PaintBlock block;
            if (limit <= 0f)
            {
                if (visible >= .5f) return default(PaintBlock);
                block = Say("Covered by " + cover + ", although its texture is transparent here.", "The brush can't read transparency from its shader (" + shader + "). " + hide);
            }
            else if (visible < limit)
                block = Say("Covered by " + cover + ", although it looks see-through here.", "Its texture and its alpha mask repeat differently, so the brush can't tell where the holes are. " + hide);
            else if (visible < .95f)
                block = Say("Covered by " + cover + ", which is still " + Percent(visible) + " visible here.", "The brush passes only where it is below " + Percent(System.Math.Min(1f, limit)) + ". " + hide);
            else return default(PaintBlock);
            block.AtPointer = true;
            return block;
        }
        private static string Percent(float value) { return System.Math.Max(1, (int)System.Math.Round(value * 100)).ToString(System.Globalization.CultureInfo.InvariantCulture) + "%"; }

        internal static PaintBlock InvisiblePart(string mesh, bool multi)
        {
            PaintBlock block = Unsee("This part of " + mesh + " is invisible.", multi ?
                "To paint what is under it, turn on Brush passes through invisible parts of checked meshes." :
                "You won't see this color while its texture is transparent here.");
            block.AtPointer = true;
            return block;
        }

        // "the face" and "Face" are the same words to a reader.
        private static string Bare(string label) { return label.StartsWith("the ", System.StringComparison.OrdinalIgnoreCase) ? label.Substring(4) : label; }
        internal static bool SameLabel(string a, string b) { return string.Equals(Bare(a), Bare(b), System.StringComparison.OrdinalIgnoreCase); }
        internal static string DistinctLabel(string owner, string mesh, int slot)
        {
            string place = SameLabel(owner, mesh) ? "" : mesh;
            if (slot > 0) place += (place.Length == 0 ? "" : ", ") + "slot " + slot;
            return Capital(Bare(owner)) + (place.Length == 0 ? "" : " (" + place + ")");
        }

        internal static string Capital(string text) { return string.IsNullOrEmpty(text) ? "" : char.ToUpperInvariant(text[0]) + text.Substring(1); }
        private static string Short(string name) { name = name ?? ""; return name.Length <= 32 ? name : name.Substring(0, 31) + "…"; }
    }

    // When the label may appear. It waits until the pointer rests, so it does not flicker while moving
    // over the model; a click shows it at once. A reason that belongs to the mesh under the pointer is
    // read again after the pointer moves; the others stay while they are true.
    internal sealed class PaintBlockTimer
    {
        internal const float Rest = .3f, Reread = .25f, Slack = 4f;
        private int key, frame = -10;
        private float x, y, since, read;
        private bool known, shown;
        private PaintBlock block;
        internal bool Shown { get { return shown; } }
        internal PaintBlock Block { get { return block; } }

        internal void Clear() { frame = -10; known = shown = false; block = default(PaintBlock); }

        // Returns true when the reason has to be read now; give it to Read.
        internal bool Update(int newKey, int newFrame, float now, float px, float py, bool pressed)
        {
            if (newFrame - frame > 3 || newKey != key) { known = shown = false; block = default(PaintBlock); x = px; y = py; since = now; }
            frame = newFrame; key = newKey;
            float dx = px - x, dy = py - y;
            if (dx * dx + dy * dy > Slack * Slack)
            {
                x = px; y = py; since = now;
                if (block.AtPointer) { known = shown = false; block = default(PaintBlock); }
            }
            if (!shown && !pressed && now - since < Rest) return false;
            return !known || pressed || now - read >= Reread;
        }
        internal void Read(PaintBlock value, float now) { block = value; known = true; shown = value.Found; read = now; }
    }

    internal static class PaintBlockPreferences
    {
        private static ConfigEntry<bool> explain;
        internal static void Initialize(ConfigFile config)
        {
            explain = config.Bind("Painting", "ExplainBlockedPainting", true, "Show a short reason beside the pointer when painting is blocked, with what to do about it.");
        }
        internal static bool Explain
        {
            get { return explain == null || explain.Value; }
            set { if (explain != null && explain.Value != value) explain.Value = value; }
        }
    }
}
