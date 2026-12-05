using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.40.0). Body and face overlays/underlays of the Skin Overlay Mod
    // (KSOX). The mod is optional and is reached by reflection only.
    // While an overlay is being edited here, KSOX's stored overlay is left
    // untouched (the card keeps the original); the skin build only skips it and
    // shows our working copy instead, through KSOX's AdditionalTextures list.
    // Nothing is written to KSOX until the user presses Send back.
    internal static class SkinOverlayBridge
    {
        internal const int BodyOver = 1, FaceOver = 2, BodyUnder = 3, FaceUnder = 4;
        internal static readonly object PreviewTag = "Clothing Fit overlay edit";

        private static bool initialized;
        internal static bool Available { get; private set; }
        internal static string Problem { get; private set; }

        private static Type controllerType, texTypeType, additionalType;
        private static PropertyInfo storageProperty, additionalListProperty, additionalTexture, additionalOverlayType, additionalOrder, additionalTag;
        private static MethodInfo storageGetTexture, setOverlayTex, updateTexture, getOverlays, isShown, applyOverlays;
        private static readonly HashSet<long> hidden = new HashSet<long>();

        internal static void Initialize()
        {
            if (initialized) return;
            initialized = true;
            try
            {
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    Type found;
                    try { found = assembly.GetType("KoiSkinOverlayX.KoiSkinOverlayController", false); }
                    catch (Exception) { continue; }
                    if (found == null) continue;
                    controllerType = found;
                    texTypeType = assembly.GetType("KoiSkinOverlayX.TexType", false);
                    additionalType = assembly.GetType("KoiSkinOverlayX.AdditionalTexture", false);
                    break;
                }
                if (controllerType == null) { Problem = "The Skin Overlay Mod (KSOX) is not installed."; return; }
                if (texTypeType == null || additionalType == null) throw new MissingMemberException("TexType or AdditionalTexture");
                const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
                storageProperty = controllerType.GetProperty("OverlayStorage", Any);
                additionalListProperty = controllerType.GetProperty("AdditionalTextures", Any);
                setOverlayTex = controllerType.GetMethod("SetOverlayTex", Any, null, new[] { typeof(byte[]), texTypeType }, null);
                updateTexture = controllerType.GetMethod("UpdateTexture", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, null, new[] { typeof(ChaControl), texTypeType }, null);
                getOverlays = controllerType.GetMethod("GetOverlayTextures", Any, null, new[] { texTypeType }, null);
                isShown = controllerType.GetMethod("IsShown", Any, null, new[] { texTypeType }, null);
                applyOverlays = controllerType.GetMethod("ApplyOverlays", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                    null, new[] { typeof(RenderTexture), typeof(IEnumerable<Texture2D>) }, null);
                storageGetTexture = storageProperty == null ? null : storageProperty.PropertyType.GetMethod("GetTexture", Any, null, new[] { texTypeType }, null);
                additionalTexture = additionalType.GetProperty("Texture");
                additionalOverlayType = additionalType.GetProperty("OverlayType");
                additionalOrder = additionalType.GetProperty("ApplyOrder");
                additionalTag = additionalType.GetProperty("Tag");
                if (additionalListProperty == null || setOverlayTex == null || updateTexture == null || getOverlays == null || storageGetTexture == null ||
                    additionalTexture == null || additionalOverlayType == null || additionalOrder == null || additionalTag == null)
                    throw new MissingMemberException("A Skin Overlay Mod member needed for painting was not found.");
                var harmony = new Harmony("codex.koikatsu.clothingfitpreview.skinoverlay");
                harmony.Patch(getOverlays, new HarmonyMethod(typeof(SkinOverlayBridge).GetMethod("HideStoredPrefix", BindingFlags.Static | BindingFlags.NonPublic)));
                Available = true;
            }
            catch (Exception ex)
            {
                Available = false;
                Problem = "This Skin Overlay Mod version is not supported by Texture Painting (" + ex.Message + "). Overlay editing is turned off.";
            }
        }

        private static long HiddenKey(UnityEngine.Object controller, int type) { return ((long)controller.GetInstanceID() << 8) ^ type; }

        // While hidden, the stored overlay is skipped; our preview (an additional
        // texture) and other plugins' additional textures are still drawn.
        private static bool HideStoredPrefix(object __instance, object[] __args, ref IEnumerable<Texture2D> __result)
        {
            try
            {
                var component = __instance as Component;
                if (component == null || __args == null || __args.Length == 0 || hidden.Count == 0) return true;
                int type = Convert.ToInt32(__args[0]);
                if (!hidden.Contains(HiddenKey(component, type))) return true;
                var result = new List<KeyValuePair<int, Texture2D>>();
                var list = additionalListProperty.GetValue(__instance, null) as IEnumerable;
                if (list != null)
                    foreach (var item in list)
                    {
                        if (item == null || Convert.ToInt32(additionalOverlayType.GetValue(item, null)) != type) continue;
                        var texture = additionalTexture.GetValue(item, null) as Texture2D;
                        if (texture) result.Add(new KeyValuePair<int, Texture2D>((int)additionalOrder.GetValue(item, null), texture));
                    }
                result.Sort(delegate (KeyValuePair<int, Texture2D> a, KeyValuePair<int, Texture2D> b) { return a.Key.CompareTo(b.Key); });
                var textures = new List<Texture2D>(result.Count);
                foreach (var pair in result) textures.Add(pair.Value);
                __result = textures;
                return false;
            }
            catch (Exception) { return true; }
        }

        private static Component Controller(ChaControl character)
        {
            return Available && character ? character.GetComponent(controllerType) : null;
        }

        private static object TypeValue(int type) { return Enum.ToObject(texTypeType, type); }

        internal static bool Ready(ChaControl character) { return Controller(character) != null; }

        internal static Texture2D Stored(ChaControl character, int type)
        {
            var controller = Controller(character);
            if (controller == null) return null;
            var storage = storageProperty.GetValue(controller, null);
            return storage == null ? null : storageGetTexture.Invoke(storage, new[] { TypeValue(type) }) as Texture2D;
        }

        internal static bool StoredShown(ChaControl character, int type)
        {
            var controller = Controller(character);
            if (controller == null || isShown == null)
                throw new InvalidOperationException("The Skin Overlay Mod cannot report whether the skin artwork is visible.");
            return (bool)isShown.Invoke(controller, new[] { TypeValue(type) });
        }

        internal static List<Texture2D> OtherSkinTextures(ChaControl character, int type, Texture2D stored)
        {
            var controller = Controller(character);
            if (controller == null || applyOverlays == null)
                throw new InvalidOperationException("The Skin Overlay Mod cannot render the skin artwork.");
            if (hidden.Contains(HiddenKey(controller, type)))
                throw new SkinCaptureMismatchException("A direct " + (type == BodyOver || type == BodyUnder ? "body" : "face") +
                    " skin edit is already previewing this artwork.");
            var ordered = (IEnumerable<Texture2D>)getOverlays.Invoke(controller, new[] { TypeValue(type) });
            var others = new List<Texture2D>(ordered);
            // KSOX returns the visible stored texture first, then additional textures in draw order.
            if (stored && StoredShown(character, type))
            {
                if (others.Count == 0 || others[0] != stored)
                    throw new SkinCaptureMismatchException("Another skin effect changed the order of the character's artwork.");
                others.RemoveAt(0);
            }
            return others;
        }

        internal static void ApplySkinTextures(RenderTexture destination, List<Texture2D> textures)
        {
            if (textures.Count != 0) applyOverlays.Invoke(null, new object[] { destination, textures });
        }

        // png null removes the overlay of this type for the current outfit.
        internal static void Send(ChaControl character, int type, byte[] png)
        {
            var controller = Controller(character);
            if (controller == null) throw new InvalidOperationException(Problem ?? "The Skin Overlay Mod is not ready on this character.");
            setOverlayTex.Invoke(controller, new object[] { png, TypeValue(type) });
        }

        internal static void SetHidden(ChaControl character, int type, bool hide)
        {
            var controller = Controller(character);
            if (controller == null) return;
            long key = HiddenKey(controller, type);
            if (hide) hidden.Add(key); else hidden.Remove(key);
        }

        // texture null removes our preview of this type.
        internal static void SetPreview(ChaControl character, int type, Texture2D texture)
        {
            var controller = Controller(character);
            if (controller == null) return;
            var list = additionalListProperty.GetValue(controller, null) as IList;
            if (list == null) return;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var item = list[i];
                if (item != null && ReferenceEquals(additionalTag.GetValue(item, null), PreviewTag) &&
                    Convert.ToInt32(additionalOverlayType.GetValue(item, null)) == type) list.RemoveAt(i);
            }
            if (texture) list.Add(Activator.CreateInstance(additionalType, new object[] { texture, TypeValue(type), PreviewTag }));
        }

        internal static void Rebuild(ChaControl character, int type)
        {
            if (Controller(character) == null) return;
            updateTexture.Invoke(null, new object[] { character, TypeValue(type) });
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private const int OverlayMode = 5;
        private int overlayType = SkinOverlayBridge.BodyOver;

        private static string OverlayProperty(int type)
        {
            switch (type)
            {
                case SkinOverlayBridge.BodyOver: return "ksox:BodyOver";
                case SkinOverlayBridge.FaceOver: return "ksox:FaceOver";
                case SkinOverlayBridge.BodyUnder: return "ksox:BodyUnder";
                default: return "ksox:FaceUnder";
            }
        }
        internal static bool IsOverlayProperty(string property) { return property != null && property.StartsWith("ksox:", StringComparison.Ordinal); }
        private static int OverlayTypeOf(string property)
        {
            for (int type = 1; type <= 4; type++) if (OverlayProperty(type) == property) return type;
            return 0;
        }
        private static string OverlayLabel(int type)
        {
            switch (type)
            {
                case SkinOverlayBridge.BodyOver: return "Body overlay";
                case SkinOverlayBridge.FaceOver: return "Face overlay";
                case SkinOverlayBridge.BodyUnder: return "Body underlay";
                default: return "Face underlay";
            }
        }
        private bool ViewingOverlay { get { return document != null && IsOverlayProperty(document.Property); } }

        // 1 body skin material, 2 face skin material, 0 anything else.
        private int SkinPart(Renderer piece, int index)
        {
            if (!character || !piece) return 0;
            var material = LookupOriginalMaskMaterial(piece, index);
            if (!material) return 0;
            var part = ClothingUvController.PartOf(character, piece);
            if (part == CharacterUvPart.Body && SameSkinMaterial(material, character.customMatBody)) return 1;
            if (part == CharacterUvPart.Face && SameSkinMaterial(material, character.customMatFace)) return 2;
            return 0;
        }
        private static bool SameSkinMaterial(Material material, Material skin)
        {
            return skin && (material == skin || CleanMultiMaterialName(material.name) == CleanMultiMaterialName(skin.name));
        }

        // ---- Live state: which overlays are being edited, their preview images ----

        private sealed class OverlayEdit { internal TexturePaintDocument Document; internal Texture2D Texture; internal long Revision = -1; internal uint[] SeamPairs; internal int Padded = -1; internal bool Live; }
        private readonly Dictionary<int, OverlayEdit> overlayEdits = new Dictionary<int, OverlayEdit>();
        private ChaControl overlayCharacter;
        private int overlayOutfit = -1;
        private float nextOverlaySync;

        private static byte[] RenderOverlayPixels(TexturePaintDocument doc)
        {
            try { return doc.RenderLayerOverlay(); }
            catch (InvalidOperationException) { return null; } // no visible paint: empty overlay
        }

        // By Claude (0.41.6): the overlay preview and Send back now use the same
        // edge padding and UV seam protection as other textures.
        private static byte[] PaddedOverlayPixels(TexturePaintDocument doc, uint[] seams)
        {
            int padded;
            return PaddedOverlayPixels(doc, seams, out padded);
        }
        private static byte[] PaddedOverlayPixels(TexturePaintDocument doc, uint[] seams, out int padded)
        {
            padded = -1;
            byte[] pixels = RenderOverlayPixels(doc);
            if (pixels == null || seams == null || seams.Length == 0) return pixels;
            return TexturePaintGpuSeams.ApplyOverEmpty(pixels, seams, out padded);
        }

        // Shown under the seam settings while a skin overlay is in 2D view.
        private string OverlayPaddingNote()
        {
            OverlayEdit edit;
            if (!ViewingOverlay || !overlayEdits.TryGetValue(OverlayTypeOf(document.Property), out edit) || edit.Document != document) return null;
            if (!exportPadding) return null;
            if (edit.SeamPairs == null) return "Overlay on the model: edge padding is not prepared yet.";
            if (edit.Padded < 0) return "Overlay on the model: edge padding is ready.";
            return "Overlay on the model: " + edit.Padded + " edge pixels filled at the last update.";
        }

        // Seam pairs need this overlay's painting surface, so they are prepared
        // while it is the texture shown in 2D view and kept for later.
        private uint[] OverlaySeams(OverlayEdit edit, TexturePaintDocument doc)
        {
            if (!exportPadding) return null;
            if (doc != document || mode != OverlayMode || surface == null || Busy || gesture) return edit.SeamPairs;
            try { EnsureGpuSeams(); }
            catch (Exception) { return edit.SeamPairs; }
            return gpuSeamPairs != null && gpuSeamPairs.Length != 0 ? gpuSeamPairs : null;
        }

        private uint[] StoredOverlaySeams(TexturePaintDocument doc)
        {
            OverlayEdit edit;
            if (!exportPadding || !overlayEdits.TryGetValue(OverlayTypeOf(doc.Property), out edit) || edit.Document != doc) return null;
            return OverlaySeams(edit, doc);
        }

        private void ReleaseOverlayEdit(ChaControl owner, int type, OverlayEdit edit)
        {
            try
            {
                // By Claude (0.43.4): only an edit shown on the model needs the skin rebuilt.
                if (owner && edit.Live)
                {
                    SkinOverlayBridge.SetPreview(owner, type, null);
                    SkinOverlayBridge.SetHidden(owner, type, false);
                    SkinOverlayBridge.Rebuild(owner, type);
                }
            }
            finally { if (edit.Texture) UnityEngine.Object.Destroy(edit.Texture); }
        }

        private void ReleaseAllOverlayEdits()
        {
            foreach (var pair in overlayEdits) ReleaseOverlayEdit(overlayCharacter, pair.Key, pair.Value);
            overlayEdits.Clear();
        }

        // From Tick. The model shows the working copy after each stroke ends.
        private void SyncOverlayEdits()
        {
            if (overlayEdits.Count == 0 && documents.Count == 0) return;
            SkinOverlayBridge.Initialize();
            if (!SkinOverlayBridge.Available) return;
            if (overlayCharacter != character) { ReleaseAllOverlayEdits(); overlayCharacter = character; }
            // Overlays belong to one outfit: edits started on another outfit are
            // closed without changing either outfit's overlay.
            int outfit = character ? character.fileStatus.coordinateType : -1;
            if (overlayEdits.Count == 0) overlayOutfit = outfit;
            else if (outfit != overlayOutfit)
            {
                if (Busy || gesture) return;
                var stale = OpenOverlayDocuments();
                foreach (var doc in stale) { string key = DocumentKey(doc); if (key != null) CloseWorkingDocumentConfirmed(key, doc); }
                ReleaseAllOverlayEdits(); overlayOutfit = outfit;
                if (stale.Count != 0) Message("The outfit changed, so the skin overlay edits were closed. The overlays on the card were not changed.");
            }
            if (Time.realtimeSinceStartup < nextOverlaySync) return;
            // By Claude (0.41.7): refresh faster while a stroke is shown live.
            bool stroking = document != null && IsOverlayProperty(document.Property) && (document.InStroke || gesture || Busy);
            nextOverlaySync = Time.realtimeSinceStartup + (skinGpuHandle != IntPtr.Zero && placementOverlayDirty ? .067f : stroking ? .1f : .2f);
            var wanted = new Dictionary<int, TexturePaintDocument>();
            if (character)
                foreach (var entry in documents.Values)
                    if (entry.Document != null && IsOverlayProperty(entry.Document.Property) && entry.Renderer && entry.Renderer.transform.IsChildOf(character.transform))
                        wanted[OverlayTypeOf(entry.Document.Property)] = entry.Document;
            var ended = new List<int>();
            foreach (var pair in overlayEdits)
            {
                TexturePaintDocument doc;
                if (!wanted.TryGetValue(pair.Key, out doc) || doc != pair.Value.Document) ended.Add(pair.Key);
            }
            foreach (int type in ended) { ReleaseOverlayEdit(character, type, overlayEdits[type]); overlayEdits.Remove(type); }
            foreach (var pair in wanted)
            {
                OverlayEdit edit;
                if (!overlayEdits.TryGetValue(pair.Key, out edit))
                {
                    edit = new OverlayEdit { Document = pair.Value };
                    overlayEdits.Add(pair.Key, edit);
                }
                // By Claude (0.43.4): a Material Editor texture covers this skin, so the
                // overlay cannot be seen on the model. Rebuilding the skin for a preview
                // would only flash the uncovered skin for one frame, so the model is left
                // alone; the overlay is still edited in 2D view and can be sent back.
                if (SkinCoveredByMaterialEditor(pair.Key))
                {
                    if (edit.Live)
                    {
                        SkinOverlayBridge.SetPreview(character, pair.Key, null);
                        SkinOverlayBridge.SetHidden(character, pair.Key, false);
                        SkinOverlayBridge.Rebuild(character, pair.Key);
                        edit.Live = false;
                    }
                    edit.Revision = -1;
                    continue;
                }
                if (!edit.Live) { SkinOverlayBridge.SetHidden(character, pair.Key, true); edit.Live = true; edit.Revision = -1; }
                var doc = edit.Document;
                if (PlacementOverlayPreview(doc))
                {
                    try { CopyPlacementToOverlay(edit, pair.Key); }
                    catch (Exception ex) { Message("The overlay preview could not be updated: " + ex.Message); }
                    continue;
                }
                // By Claude (0.41.7): while painting on the model, show the GPU's live
                // painted image (already edge padded) instead of waiting for the stroke to end.
                if (doc == document && (doc.InStroke || gesture || Busy) && GpuPreviewCurrent(gpuMain))
                {
                    SkinOverlayBridge.SetPreview(character, pair.Key, gpuMain.Preview);
                    SkinOverlayBridge.Rebuild(character, pair.Key);
                    edit.Revision = -1;
                    continue;
                }
                uint[] seams = OverlaySeams(edit, doc);
                if (!ReferenceEquals(seams, edit.SeamPairs)) { edit.SeamPairs = seams; edit.Revision = -1; }
                if (doc.GpuRevision == edit.Revision || doc.InStroke || Busy || gesture) continue;
                try
                {
                    int padded;
                    byte[] pixels = PaddedOverlayPixels(doc, edit.SeamPairs, out padded) ?? new byte[doc.Width * doc.Height * 4];
                    edit.Padded = padded;
                    if (!edit.Texture || edit.Texture.width != doc.Width || edit.Texture.height != doc.Height)
                    {
                        if (edit.Texture) UnityEngine.Object.Destroy(edit.Texture);
                        edit.Texture = new Texture2D(doc.Width, doc.Height, TextureFormat.RGBA32, false, false)
                        { name = "Clothing Fit " + OverlayLabel(pair.Key), hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
                    }
                    edit.Texture.LoadRawTextureData(pixels); edit.Texture.Apply(false, false);
                    SkinOverlayBridge.SetPreview(character, pair.Key, edit.Texture);
                    SkinOverlayBridge.Rebuild(character, pair.Key);
                    edit.Revision = doc.GpuRevision;
                }
                catch (Exception ex) { edit.Revision = doc.GpuRevision; Message("The overlay preview could not be updated: " + ex.Message); }
            }
        }

        // ---- Opening, sending back and discarding ----

        // Called from ChooseTarget for the overlay mode: the document's own base is
        // transparent, and the overlay currently on the card is its first layer, so
        // erasing that layer really removes overlay pixels.
        private TexturePaintDocument CreateOverlayDocument(int type, string identity)
        {
            var stored = SkinOverlayBridge.Stored(character, type);
            int size = type == SkinOverlayBridge.BodyOver || type == SkinOverlayBridge.BodyUnder ? 2048 : 1024;
            int width = stored ? stored.width : size, height = stored ? stored.height : size;
            EnsureDocumentBudget(width, height);
            var working = new TexturePaintDocument(width, height, new byte[width * height * 4], identity, OverlayProperty(type), true);
            if (stored) working.LoadStartingLayer(ReadPaintPixels(stored), "Overlay on the card");
            return working;
        }

        private string DocumentKey(TexturePaintDocument doc)
        {
            foreach (var pair in documents) if (pair.Value.Document == doc) return pair.Key;
            return null;
        }

        private void SendOverlayBack() { if (!ViewingOverlay) return; SendOverlay(document); }
        private void DiscardOverlayEdits() { if (!ViewingOverlay) return; DiscardOverlay(document); }

        private void SendOverlay(TexturePaintDocument doc)
        {
            if (Busy || gesture || doc.InStroke) throw new InvalidOperationException("Finish the current stroke first.");
            int type = OverlayTypeOf(doc.Property);
            byte[] pixels = PaddedOverlayPixels(doc, StoredOverlaySeams(doc));
            byte[] png = null;
            if (pixels != null)
            {
                var image = new Texture2D(doc.Width, doc.Height, TextureFormat.RGBA32, false, false);
                try { image.LoadRawTextureData(pixels); image.Apply(false, false); png = image.EncodeToPNG(); }
                finally { UnityEngine.Object.Destroy(image); }
            }
            SkinOverlayBridge.Send(character, type, png);
            string key = DocumentKey(doc);
            if (key != null) CloseWorkingDocumentConfirmed(key, doc);
            Message(OverlayLabel(type) + (png == null ? " was cleared" : " was sent back") + " to the Skin Overlay Mod. Save the character card to keep it.");
        }

        private void DiscardOverlay(TexturePaintDocument doc)
        {
            if (Busy || gesture || doc.InStroke) throw new InvalidOperationException("Finish the current stroke first.");
            int type = OverlayTypeOf(doc.Property);
            string key = DocumentKey(doc);
            if (key != null) CloseWorkingDocumentConfirmed(key, doc);
            Message(OverlayLabel(type) + " edits were discarded. The overlay on the card was not changed.");
        }

        // Before a project closes or switches: unsent overlays are never sent
        // silently. Send back, Discard, or Cancel to keep editing.
        private void AskAboutOpenOverlays(Action next)
        {
            var open = OpenOverlayDocuments();
            if (open.Count == 0 || !character) { next(); return; }
            var names = new List<string>();
            foreach (var doc in open) names.Add(OverlayLabel(OverlayTypeOf(doc.Property)));
            AskProject("Send overlay edits back?",
                string.Join(", ", names.ToArray()) + (open.Count == 1 ? " is" : " are") + " being edited here and " + (open.Count == 1 ? "has" : "have") +
                " not been sent back. Send back gives your edits to the Skin Overlay Mod. Discard leaves the overlays on the card unchanged. Cancel keeps editing.",
                "Send back", delegate { foreach (var doc in OpenOverlayDocuments()) SendOverlay(doc); next(); },
                "Discard", delegate { foreach (var doc in OpenOverlayDocuments()) DiscardOverlay(doc); next(); });
        }

        private List<TexturePaintDocument> OpenOverlayDocuments()
        {
            var list = new List<TexturePaintDocument>();
            foreach (var entry in documents.Values)
                if (entry.Document != null && IsOverlayProperty(entry.Document.Property) && !list.Contains(entry.Document)) list.Add(entry.Document);
            return list;
        }

        // ---- Material Editor texture on the skin (By Claude, 0.43.4) ----
        // Material Editor can replace the body or face Main texture with its own
        // saved image. It puts that image back after every skin rebuild, so Skin
        // Overlay Mod overlays and underlays are covered and cannot be seen.
        private static MethodInfo materialEditorTextureOriginal;
        private static bool materialEditorTextureLookup;
        private ChaControl skinCoverCharacter;
        private float nextSkinCoverCheck;
        private bool bodySkinCovered, faceSkinCovered;

        private bool SkinCoveredByMaterialEditor(int type)
        {
            if (skinCoverCharacter != character || Time.realtimeSinceStartup >= nextSkinCoverCheck)
            {
                skinCoverCharacter = character;
                nextSkinCoverCheck = Time.realtimeSinceStartup + .5f;
                bodySkinCovered = faceSkinCovered = false;
                try
                {
                    var controller = character && MaterialEditorApi.Controller != null && MaterialEditorApi.Kind != null ? character.GetComponent(MaterialEditorApi.Controller) : null;
                    if (controller != null)
                    {
                        if (!materialEditorTextureLookup)
                        {
                            materialEditorTextureLookup = true;
                            materialEditorTextureOriginal = MaterialEditorApi.Controller.GetMethod("GetMaterialTextureOriginal",
                                new[] { typeof(int), MaterialEditorApi.Kind, typeof(Material), typeof(string), typeof(GameObject) });
                        }
                        object kind = Enum.Parse(MaterialEditorApi.Kind, "Character");
                        bodySkinCovered = MaterialEditorReplacesMainTexture(controller, kind, character.customMatBody);
                        faceSkinCovered = MaterialEditorReplacesMainTexture(controller, kind, character.customMatFace);
                    }
                }
                catch (Exception) { bodySkinCovered = faceSkinCovered = false; }
            }
            return type == SkinOverlayBridge.BodyOver || type == SkinOverlayBridge.BodyUnder ? bodySkinCovered : faceSkinCovered;
        }

        private static bool MaterialEditorReplacesMainTexture(Component controller, object kind, Material material)
        {
            if (!material) return false;
            var arguments = new object[] { 0, kind, material, "MainTex", controller.gameObject };
            if (materialEditorTextureOriginal != null)
            {
                object original = materialEditorTextureOriginal.Invoke(controller, arguments);
                return original is bool && !(bool)original;
            }
            return MaterialEditorApi.Get != null && MaterialEditorApi.Get.Invoke(controller, arguments) as Texture != null;
        }

        // ---- UI ----

        private GUIStyle overlaySendStyle;

        // Under the texture buttons, only for the body or face skin material.
        private void DrawSkinOverlayTargets(UiTheme theme)
        {
            if (PaintAcrossCheckedMeshes || !target) return;
            int part = SkinPart(target, slot);
            // Body artwork is now available from New layer from. Keep the face workflow here.
            if (part != 2) return;
            SkinOverlayBridge.Initialize();
            bool before = GUI.enabled;
            GUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent("Skin overlays:", "Body and face overlays and underlays of the Skin Overlay Mod, for the current outfit."), GUILayout.ExpandWidth(false));
            int over = part == 1 ? SkinOverlayBridge.BodyOver : SkinOverlayBridge.FaceOver;
            int under = part == 1 ? SkinOverlayBridge.BodyUnder : SkinOverlayBridge.FaceUnder;
            foreach (int type in new[] { over, under })
            {
                bool ready = SkinOverlayBridge.Available && SkinOverlayBridge.Ready(character);
                string tip = !ready ? (SkinOverlayBridge.Problem ?? "The Skin Overlay Mod is not ready on this character.") :
                    type == over ? "Edit the overlay drawn on top of almost everything on the " + (part == 1 ? "body" : "face") + ". The character card keeps its current overlay until you press Send back."
                                 : "Edit the underlay drawn under tattoos, blush and other skin details on the " + (part == 1 ? "body" : "face") + ". The character card keeps its current underlay until you press Send back.";
                GUI.enabled = before && ready;
                bool selected = mode == OverlayMode && overlayType == type && document != null;
                if (GUILayout.Button(new GUIContent(OverlayLabel(type), ready ? tip + SelectionCarryTooltip : tip), selected ? theme.SubTabSelected : theme.WrappedButton))
                {
                    int chosen = type;
                    Attempt(delegate { overlayType = chosen; ChangeViewedTexture(target, slot, OverlayMode); if (document != null) inspect = 5; });
                }
            }
            GUI.enabled = before;
            GUILayout.EndHorizontal();
        }

        private void DrawOverlayActions(UiTheme theme)
        {
            if (!ViewingOverlay) return;
            int type = OverlayTypeOf(document.Property);
            if (overlaySendStyle == null)
            {
                overlaySendStyle = new GUIStyle(GUI.skin.button) { fontStyle = FontStyle.Bold, fontSize = 13, wordWrap = true };
                overlaySendStyle.normal.background = Solid(new Color(.10f, .62f, .52f));
                overlaySendStyle.hover.background = Solid(new Color(.14f, .72f, .60f));
                overlaySendStyle.active.background = Solid(new Color(.08f, .50f, .42f));
                overlaySendStyle.normal.textColor = overlaySendStyle.hover.textColor = overlaySendStyle.active.textColor = Color.white;
            }
            // By Claude (0.43.4)
            if (SkinCoveredByMaterialEditor(type))
            {
                GUIStyle covered = new GUIStyle(theme.DangerWrappedButton); covered.normal.textColor = covered.hover.textColor = Color.white;
                string part = type == SkinOverlayBridge.BodyOver || type == SkinOverlayBridge.BodyUnder ? "body" : "face";
                GUILayout.Label(new GUIContent("Material Editor replaces this " + part + " texture, so the " + OverlayLabel(type).ToLowerInvariant() + " is not shown on the model",
                    "This character's " + part + " uses a texture set in Material Editor, and it covers the Skin Overlay Mod " + (type == SkinOverlayBridge.BodyOver || type == SkinOverlayBridge.FaceOver ? "overlay" : "underlay") +
                    ". You can still edit it here in the 2D view and send it back, but it only becomes visible on the character if that Material Editor texture is removed. " +
                    "To change what you see on the model, paint the Main texture instead."), covered, GUILayout.ExpandWidth(true));
            }
            GUILayout.Label(OverlayLabel(type) + " is being edited here. The character card still has the original until you press Send back.", theme.MeshDetail);
            bool before = GUI.enabled;
            GUI.enabled = before && !Busy && !gesture && !document.InStroke;
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent("Send back to Skin Overlay Mod", "Give the edited " + OverlayLabel(type).ToLowerInvariant() + " to the Skin Overlay Mod for the current outfit, then close it here. All visible layers are combined into one image. Save the character card to keep it."),
                overlaySendStyle, GUILayout.Height(32)))
                Attempt(SendOverlayBack);
            if (GUILayout.Button(new GUIContent("Discard edits", "Close this " + OverlayLabel(type).ToLowerInvariant() + " without changing the card. The original overlay is shown again."),
                theme.DangerWrappedButton, GUILayout.Width(140), GUILayout.Height(32)))
                Attempt(DiscardOverlayEdits);
            GUILayout.EndHorizontal();
            GUI.enabled = before;
        }
    }
}
