using BepInEx.Configuration;
namespace ClothingFitPreview
{
    // By Claude (0.50.285): "Hide paths on materials you're not painting". On by default (user request).
    internal static class PathListPreferences
    {
        private static ConfigEntry<bool> hideOthers, open; // open: By Claude (0.50.289)
        internal static void Initialize(ConfigFile config)
        {
            hideOthers = config.Bind("Painting", "HidePathsOnOtherMaterials", true, "Leave paths that belong to other materials out of the Path tool's list. They are kept, and come back when you paint their material.");
            open = config.Bind("Painting", "PathListOpen", true, "Show the Path tool's list of paths. When closed, one line names the chosen path.");
        }
        internal static bool HideOthers
        {
            get { return hideOthers == null || hideOthers.Value; }
            set { if (hideOthers != null && hideOthers.Value != value) hideOthers.Value = value; }
        }
        internal static bool Open
        {
            get { return open == null || open.Value; }
            set { if (open != null && open.Value != value) open.Value = value; }
        }
    }
}
