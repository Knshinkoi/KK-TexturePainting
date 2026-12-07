using System;
using System.Reflection;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // Custom clothing may expose its own _ColorMask on the visible material.
    // Otherwise KK usually keeps the mask inside a per-clothing-part generator.
    internal sealed class ClothingColorMaskBinding
    {
        private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly FieldInfo CreateMaterial = typeof(CustomTextureCreate).GetField("matCreate", Fields);
        private static readonly FieldInfo MainInput = typeof(CustomTextureCreate).GetField("texMain", Fields);
        private readonly ChaControl character;
        private readonly Renderer renderer;
        private readonly bool sub;
        private readonly int kind, group;
        internal readonly CustomTextureCreate Generator;
        internal readonly Material Creator;
        internal readonly string Key, EditIdentity;
        private readonly ListInfoBase info;
        private readonly ChaClothesComponent component;
        private readonly bool highPoly;
        private readonly string assetBundle, assetName;
        private Texture rawAsset, releasedMask;
        private bool rawAssetMissing;
        // A blank direct slot may compete with a Studio mask. Keep the asset
        // lookup (including a miss) while polling for an overlay or live generator.
        private ClothingColorMaskBinding releasedCandidate;
        private readonly Material displaySource;
        private readonly int displaySlot;
        private readonly bool startedBlank;
        internal bool IsMaterialMask { get { return !ReferenceEquals(displaySource,null); } }

        internal bool RedUsesFourthColor { get { return sub && kind == 2; } }
        internal Texture Mask
        {
            get
            {
                if (IsMaterialMask) return AssignedMask(displaySource);
                if (Generator != null) return AssignedMask(Creator);
                return releasedMask;
            }
        }
        internal bool HasSource { get { return Mask != null; } }
        internal bool CanEdit { get { return HasSource || IsBlankSlot(displaySource); } }
        internal Texture Base { get { return Generator == null ? null : MainInput.GetValue(Generator) as Texture; } }
        internal RenderTexture Output { get { return Generator == null ? null : Generator.GetCreateTexture() as RenderTexture; } }
        internal int Width { get { Texture mask = Mask; return mask ? mask.width : 0; } }
        internal int Height { get { Texture mask = Mask; return mask ? mask.height : 0; } }
        // The stock cf_m_clothesN_create declares identity ST for _ColorMask.
        internal Vector2 Scale { get { return IsMaterialMask ? displaySource.GetTextureScale("_ColorMask") : Creator ? Creator.GetTextureScale("_ColorMask") : Vector2.one; } }
        internal Vector2 Offset { get { return IsMaterialMask ? displaySource.GetTextureOffset("_ColorMask") : Creator ? Creator.GetTextureOffset("_ColorMask") : Vector2.zero; } }
        internal bool Repeat { get { Texture mask = Mask; return !mask || mask.wrapMode == TextureWrapMode.Repeat; } }
        internal bool MainRepeat { get { RenderTexture image = Output; return image && image.wrapMode == TextureWrapMode.Repeat; } }

        private static bool IsEmptyMask(Texture tex)
        { return !tex || tex == Texture2D.whiteTexture || tex == Texture2D.blackTexture; }

        private static bool IsBlankSlot(Material display)
        { return display && display.HasProperty("_ColorMask") && IsEmptyMask(display.GetTexture("_ColorMask")); }

        private static Texture UsableMask(Texture tex)
        { return !IsEmptyMask(tex) && (tex is Texture2D || tex is RenderTexture) ? tex : null; }

        private static Texture AssignedMask(Material display)
        {
            if (!display || !display.HasProperty("_ColorMask")) return null;
            return UsableMask(display.GetTexture("_ColorMask"));
        }

        private ClothingColorMaskBinding(ChaControl who, Renderer piece, int slot, Material display)
        {
            character = who; renderer = piece; displaySlot = slot; displaySource = display;
            startedBlank = IsBlankSlot(display);
            string path = piece.name;
            for (var node = piece.transform.parent; node && node != who.transform; node = node.parent)
                path = node.name + "/" + path;
            EditIdentity = "Material Color mask|" + path + "|" + slot + "|" + display.name.Replace(" (Instance)", "");
            Key = EditIdentity + "@" + piece.GetInstanceID() + ":" + display.GetInstanceID();
        }

        private ClothingColorMaskBinding(ChaControl who, Renderer piece, ChaClothesComponent garment, bool isSub, int part, int groupIndex,
            CustomTextureCreate generator, Material material, ListInfoBase source)
        {
            character = who; renderer = piece; component = garment; sub = isSub; kind = part; group = groupIndex;
            Generator = generator; Creator = material; info = source; highPoly = who.hiPoly;
            EditIdentity = "Clothing Color mask|" + (sub ? "sub" : "main") + "/" + kind + "/" + group
                + "/" + info.Category + "/" + info.Id;
            Key = material ? EditIdentity + "@" + material.GetInstanceID() :
                EditIdentity + "@" + garment.GetInstanceID() + (highPoly ? "" : "_low");
            if (!material)
            {
                string name = info.GetInfo(group == 0 ? ChaListDefine.KeyType.ColorMaskTex : ChaListDefine.KeyType.ColorMask02Tex);
                if (!string.IsNullOrEmpty(name) && name != "0") assetName = highPoly ? name : name + "_low";
                string ab = info.GetInfo(group == 0 ? ChaListDefine.KeyType.ColorMaskAB : ChaListDefine.KeyType.ColorMask02AB);
                assetBundle = ab == "0" || string.IsNullOrEmpty(ab) ? info.GetInfo(ChaListDefine.KeyType.MainAB) : ab;
            }
        }

        internal Texture RefreshMask()
        {
            if (IsMaterialMask) return AssignedMask(displaySource);
            if (Generator != null) return AssignedMask(Creator);
            return ReadReleasedMask(true);
        }

        private Texture ReadReleasedMask(bool retryMissingAsset)
        {
            Texture custom = ReleasedColorMaskSource.GetOverride(character, sub, kind);
            if (!custom && !rawAsset && (!rawAssetMissing || retryMissingAsset) && assetName != null && !string.IsNullOrEmpty(assetBundle) && assetBundle != "0")
            {
                rawAsset = CommonLib.LoadAsset<Texture2D>(assetBundle, assetName, false, info.GetInfo(ChaListDefine.KeyType.MainManifest));
                rawAssetMissing = !rawAsset;
            }
            releasedMask = UsableMask(custom ? custom : rawAsset);
            return releasedMask;
        }

        private float nextOverlayCheck;
        private bool checkedOverlays, hasFinalOverlay;
        internal bool CanPreview(Material display)
        {
            if (IsMaterialMask) return display == displaySource && CanEdit;
            if (!Creator || !Output || !display || !display.HasProperty("_MainTex") || display.GetTexture("_MainTex") != Output) return false;
            if (!checkedOverlays || Time.realtimeSinceStartup >= nextOverlayCheck)
            {
                hasFinalOverlay = ReleasedColorMaskSource.HasFinalOverlay(character, sub, kind);
                checkedOverlays = true; nextOverlayCheck = Time.realtimeSinceStartup + .5f;
            }
            return !hasFinalOverlay;
        }

        // A selection is indexed by main-image pixels. A renderer mask uses
        // the same mesh UV, but its tiling and offsets are independent.
        internal bool TryGetSelectionMapping(Material display, out Vector2 scale, out Vector2 offset, out string issue,
            Vector2[] meshUvs = null, int[] triangles = null, int workingWidth = 0, int workingHeight = 0)
        {
            scale = Scale; offset = Offset; issue = null;
            if (!IsMaterialMask) return true;
            if (!display || display != displaySource || !display.HasProperty("_MainTex"))
            { issue = "This material has no Main texture to receive the selection."; return false; }
            var main = display.GetTexture("_MainTex");
            var mask = Mask;
            if (!mask && (!IsBlankSlot(display) || workingWidth <= 0 || workingHeight <= 0))
            { issue = "This material has no assigned or open Color mask to sample."; return false; }
            int width = workingWidth > 0 ? workingWidth : mask.width;
            int height = workingHeight > 0 ? workingHeight : mask.height;
            var maskWrap = mask ? mask.wrapMode : TextureWrapMode.Repeat;
            var mainWrap = main ? main.wrapMode : TextureWrapMode.Repeat;
            var mainScale = display.GetTextureScale("_MainTex");
            var mainOffset = display.GetTextureOffset("_MainTex");
            for (int axis = 0; axis < 2; axis++)
            {
                if (mainScale[axis] == 0f && scale[axis] != 0f)
                { issue = "This material repeats one position of the Main texture across different parts of the Color mask. Choose Color mask to edit it directly."; return false; }
                scale[axis] = mainScale[axis] == 0f ? 0f : scale[axis] / mainScale[axis];
                offset[axis] -= mainOffset[axis] * scale[axis];
                if (float.IsInfinity(scale[axis]) || float.IsNaN(scale[axis]) || float.IsInfinity(offset[axis]) || float.IsNaN(offset[axis]))
                { issue = "This material has an invalid texture scale or offset."; return false; }

                // Repeated main tiles can share a selection if the mask also
                // repeats a whole number of times per main tile. For clamped
                // images, identical coordinates clamp to the same edge.
                if (scale[axis] == 0f || (mainWrap == maskWrap &&
                    (scale[axis] == 1f && offset[axis] == 0f ||
                     maskWrap == TextureWrapMode.Repeat && scale[axis] == Math.Floor(scale[axis])))) continue;
                double limit = ClothingMaskUvBounds.OverhangLimit(!main ? 0 : axis == 0 ? main.width : main.height,
                    axis == 0 ? width : height, scale[axis]);
                if (meshUvs != null && triangles != null)
                {
                    int i = 0;
                    for (; i < triangles.Length; i++)
                        if (!ClothingMaskUvBounds.Inside(meshUvs[triangles[i]][axis] * mainScale[axis] + mainOffset[axis], limit)) break;
                    if (i == triangles.Length) continue;
                }
                issue = "The Main texture tiles across different regions of this material's Color mask. One Main texture selection cannot distinguish them. Choose Color mask to edit it directly.";
                return false;
            }
            return true;
        }

        // A direct mask uses its own ST. A generated one also inherits _MainTex_ST.
        internal void CheckUvMove(Material display, Vector2[] before, Vector2[] after, int[] faces)
        {
            Vector2 scale, offset;
            MeshToMask(display, out scale, out offset, before, faces, true);
            MeshToMask(display, out scale, out offset, after, faces, true);
        }

        internal void CheckStationaryUvPixels(Material display, bool maskMap, Vector2[] uv, int[] faces, List<int> moved,
            int width, int height, UvTextureCopy.PixelMap copy)
        {
            if(IsMaterialMask) return;
            var main=display.GetTexture("_MainTex");
            var mask=Mask;
            if(!main || !mask) return;
            var maskScale=Scale; var maskOffset=Offset;
            if(main.wrapMode==mask.wrapMode && maskScale==Vector2.one && maskOffset==Vector2.zero) return;

            var mainScale=display.GetTextureScale("_MainTex");
            var mainOffset=display.GetTextureOffset("_MainTex");
            var movedSet=new HashSet<int>(moved);
            UvIslandRoomLayout.Raster occupied=null;
            Action<Vector2,Vector2,Vector2> reserve=delegate(Vector2 a,Vector2 b,Vector2 c)
            {
                if(occupied==null) occupied=new UvIslandRoomLayout.Raster(width,height);
                occupied.MarkTriangle(a,b,c);
            };
            Action<Vector2,Vector2,Vector2> project=reserve;
            if(maskMap) project=delegate(Vector2 a,Vector2 b,Vector2 c)
            {
                UvIslandRoomLayout.ProjectTriangle(Vector2.Scale(a,maskScale)+maskOffset,
                    Vector2.Scale(b,maskScale)+maskOffset,Vector2.Scale(c,maskScale)+maskOffset,Repeat,reserve);
            };
            for(int i=0;i<faces.Length;i+=3)
            {
                if(movedSet.Contains(i)) continue;
                var a=Vector2.Scale(uv[faces[i]],mainScale)+mainOffset;
                var b=Vector2.Scale(uv[faces[i+1]],mainScale)+mainOffset;
                var c=Vector2.Scale(uv[faces[i+2]],mainScale)+mainOffset;
                if(InTile(a) && InTile(b) && InTile(c)) continue;
                UvIslandRoomLayout.ProjectTriangle(a,b,c,main.wrapMode==TextureWrapMode.Repeat,project);
            }
            if(occupied!=null && copy.Intersects(occupied))
                throw new InvalidOperationException("The destination would overwrite pixels sampled by another island beyond the texture edge. Choose a different spot.");
        }

        private static bool InTile(Vector2 uv) { return uv.x>=0 && uv.x<=1 && uv.y>=0 && uv.y<=1; }

        internal void MeshToMask(Material display, out Vector2 scale, out Vector2 offset, Vector2[] uvs = null, int[] triangles = null, bool uvMove = false)
        {
            if (IsMaterialMask) { scale = Scale; offset = Offset; return; }
            Vector2 maskScale = Scale, maskOffset = Offset;
            Vector2 mainScale = display.GetTextureScale("_MainTex"), mainOffset = display.GetTextureOffset("_MainTex");
            scale = Vector2.Scale(mainScale, maskScale);
            offset = Vector2.Scale(mainOffset, maskScale) + maskOffset;
            if (uvs == null || triangles == null) return;
            Texture main = display.GetTexture("_MainTex"), mask = Mask;
            bool sameWrapping = main && mask && main.wrapMode == mask.wrapMode;
            if (sameWrapping && maskScale == Vector2.one && maskOffset == Vector2.zero) return;
            double uLimit = ClothingMaskUvBounds.OverhangLimit(main ? main.width : 0, mask ? mask.width : 0, maskScale.x);
            double vLimit = ClothingMaskUvBounds.OverhangLimit(main ? main.height : 0, mask ? mask.height : 0, maskScale.y);
            for (int i = 0; i < triangles.Length; i++)
            {
                Vector2 uv = Vector2.Scale(uvs[triangles[i]], mainScale) + mainOffset;
                if (!ClothingMaskUvBounds.Inside(uv.x, uLimit) || !ClothingMaskUvBounds.Inside(uv.y, vLimit))
                    throw new InvalidOperationException(uvMove
                        ? "An affected face extends past the main texture edge where the Color mask maps differently. Moving its pixels could change the garment's colors."
                        : "This mesh extends beyond the image by a full pixel or more, and its mask uses different mapping. The brush cannot reliably reach the same spot on both images.");
            }
        }

        internal bool Current(ChaControl who, Renderer piece, int slot, Material display)
        {
            if (IsMaterialMask) return who && piece && character == who && renderer == piece && slot == displaySlot &&
                displaySource == display && (startedBlank ? IsBlankSlot(display) : HasSource);
            if (AssignedMask(display)) return false;
            if (slot != 0 || !who || !piece || character != who || renderer != piece || !component) return false;
            var array = sub ? who.ctCreateClothesSub : who.ctCreateClothes;
            var rows = sub ? who.infoParts : who.infoClothes;
            if (array == null || kind >= array.GetLength(0) || group >= array.GetLength(1)
                || array[kind, group] != Generator || rows == null || kind >= rows.Length || rows[kind] != info) return false;
            if (Generator == null)
                return who.releaseCustomInputTexture && who.hiPoly == highPoly &&
                    component == (sub ? who.GetCustomClothesSubComponent(kind) : who.GetCustomClothesComponent(kind));
            return Generator.CreateInitEnd && Creator && (CreateMaterial.GetValue(Generator) as Material) == Creator &&
                Creator.HasProperty("_MainTex") && Base && Output && HasSource;
        }

        internal bool NeedsMakerCheck
        { get { return Generator == null && (!IsMaterialMask || (startedBlank && displaySlot == 0)); } }

        internal static ClothingColorMaskBinding Find(ChaControl who, Renderer piece, int slot, Material display, ClothingColorMaskBinding previous = null)
        {
            if (!who || !piece || slot < 0) return null;
            if (AssignedMask(display)) return new ClothingColorMaskBinding(who, piece, slot, display);
            bool blank = IsBlankSlot(display);
            ClothingColorMaskBinding released = null;
            if (slot == 0 && CreateMaterial != null && MainInput != null)
            {
                var cached = previous != null && previous.IsMaterialMask ? previous.releasedCandidate : previous;
                var maker = FindMaker(who, piece, cached, out released);
                if (maker != null) return maker;
            }
            // Keep the negative lookup for a released garment so another
            // availability check can detect a new override without reloading a missing asset.
            if (!blank) return released;
            var direct = previous != null && previous.IsMaterialMask && previous.Current(who, piece, slot, display)
                ? previous : new ClothingColorMaskBinding(who, piece, slot, display);
            direct.releasedCandidate = released;
            return direct;
        }

        private static ClothingColorMaskBinding FindMaker(ChaControl who, Renderer piece,
            ClothingColorMaskBinding cached, out ClothingColorMaskBinding released)
        {
            released = null;
            for (int pass = 0; pass < 2; pass++)
            {
                bool isSub = pass != 0;
                var array = isSub ? who.ctCreateClothesSub : who.ctCreateClothes;
                var infos = isSub ? who.infoParts : who.infoClothes;
                if (array == null || infos == null) continue;
                for (int part = 0; part < array.GetLength(0) && part < infos.Length; part++)
                {
                    var garment = isSub ? who.GetCustomClothesSubComponent(part) : who.GetCustomClothesComponent(part);
                    if (!garment || infos[part] == null) continue;
                    int index = Contains(garment.rendNormal02, piece) ? 1 : -1;
                    if (garment.rendAccessory == piece || (index < 0 && (Contains(garment.rendNormal01, piece) || Contains(garment.rendAlpha01, piece)))) index = 0;
                    if (index < 0 || index >= array.GetLength(1)) continue;
                    var generator = array[part, index];
                    if (generator == null && who.releaseCustomInputTexture)
                    {
                        if (cached != null && !cached.IsMaterialMask && cached.Generator == null &&
                            cached.sub == isSub && cached.kind == part && cached.group == index && cached.Current(who, piece, 0, null))
                            released = cached;
                        else
                            released = new ClothingColorMaskBinding(who,piece,garment,isSub,part,index,null,null,infos[part]);
                        // A controller or catalog entry alone doesn't imply a usable image.
                        try { if (released.ReadReleasedMask(false)) return released; }
                        catch (InvalidOperationException) { released.releasedMask = null; }
                        continue;
                    }
                    if (generator == null || !generator.CreateInitEnd) continue;
                    var mat = CreateMaterial.GetValue(generator) as Material;
                    if (!mat || !mat.HasProperty("_ColorMask") || !mat.HasProperty("_MainTex")
                        || !(MainInput.GetValue(generator) as Texture) || !(generator.GetCreateTexture() as RenderTexture)) continue;
                    if (!AssignedMask(mat)) continue;
                    return new ClothingColorMaskBinding(who, piece, garment, isSub, part, index, generator, mat, infos[part]);
                }
            }
            return null;
        }

        private static bool Contains(Renderer[] items, Renderer piece)
        {
            return items != null && Array.IndexOf(items, piece) >= 0;
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private ClothingColorMaskBinding cachedMaskBinding, drawnMaskBinding;
        private ChaControl maskLookupCharacter;
        private Renderer maskLookupTarget;
        private int maskLookupSlot;
        private float nextMaskLookup, nextGeneratorCheck;
        private Material clothingMaskPreviewMaterial;
        private RenderTexture clothingMaskPreviewRt;
        private Texture lastMaskInput;
        private bool maskOutputDirty = true;
        private int generatorStamp, maskDrawFrame = -1;

        private ClothingColorMaskBinding ResolveClothingMask()
        {
            if (!character || !target) { cachedMaskBinding = null; return null; }
            Material display = LookupOriginalMaskMaterial(target,slot);
            if (cachedMaskBinding != null && cachedMaskBinding.Current(character, target, slot, display) &&
                (Time.realtimeSinceStartup < nextMaskLookup || !cachedMaskBinding.NeedsMakerCheck)) return cachedMaskBinding;
            if (cachedMaskBinding == null && character == maskLookupCharacter && target == maskLookupTarget && slot == maskLookupSlot
                && Time.realtimeSinceStartup < nextMaskLookup) return null;
            cachedMaskBinding = ClothingColorMaskBinding.Find(character, target, slot, display, cachedMaskBinding);
            maskLookupCharacter = character; maskLookupTarget = target; maskLookupSlot = slot; nextMaskLookup = Time.realtimeSinceStartup + .25f;
            return cachedMaskBinding;
        }

        private Material LookupOriginalMaskMaterial(Renderer piece, int selectedSlot)
        {
            if (!piece || selectedSlot < 0) return null;
            Material material;
            if (selectedSlot == 0) material = piece.sharedMaterial;
            else
            {
                Material[] slots = piece.sharedMaterials;
                material = selectedSlot < slots.Length ? slots[selectedSlot] : null;
            }
            if (material && material == previewMaterial && previewRenderer == piece && previewSlot == selectedSlot) return originalMaterial;
            if (MultiMeshPainting)
            {
                var member=FindMultiTarget(piece,selectedSlot);
                if(member!=null && member.Preview && material==member.Preview)return member.Original;
            }
            return ReferenceSource(piece,selectedSlot,material);
        }

        private void ClearClothingMaskLookup()
        {
            cachedMaskBinding = null; maskLookupCharacter = null; maskLookupTarget = null; nextMaskLookup = 0;
        }
        private bool RebindSelectedMask(ClothingColorMaskBinding current)
        {
            if(current==null || activeMaskBinding==null || current.EditIdentity!=activeMaskBinding.EditIdentity)return false;
            string oldKey=MaskDocumentKey(activeMaskBinding),newKey=MaskDocumentKey(current);
            if(newKey==oldKey)return true;
            if(MaskAliasesDiverged(document,target,slot,LookupOriginalMaskMaterial(target,slot),current))return false;
            DocumentEntry entry,existing;
            if(!documents.TryGetValue(oldKey,out entry) || entry.Document!=document ||
                (documents.TryGetValue(newKey,out existing) && existing.Document!=document))return false;
            documents.Remove(oldKey);documents[newKey]=entry;
            foreach(var working in namedTextures.Values)
                if(working.Edit.Document==document && working.RuntimeKey==oldKey)working.RuntimeKey=newKey;
            activeMaskBinding=current;entry.ObservedMask=current;maskProbeUntil=0;return true;
        }

        private bool ClothingMaskCanPreviewOnMesh
        {
            get { var binding = ResolveClothingMask(); return binding != null && activeMaskBinding != null &&
                binding.Key == activeMaskBinding.Key && binding.CanPreview(SourceMaterial()); }
        }
        private bool RedMaskUsesFourthColor
        { get { var binding = ResolveClothingMask(); return binding != null && binding.RedUsesFourthColor; } }

        private void DirtyClothingMaskPreview()
        {
            maskOutputDirty = true;
            DirtyMultiClothingMask(document);
        }

        // Poll the few shader controls the vanilla generator actually consumes,
        // without allocating readbacks or blitting a full texture while idle.
        private static readonly string[] MakerColors = {"_Color","_Color2","_Color3","_Color1_2","_Color2_2","_Color3_2"};
        private static readonly string[] MakerTextures = {"_MainTex","_ColorMask","_PatternMask1","_PatternMask2","_PatternMask3"};
        private static readonly string[] MakerFloats = {"_PatternScale1u","_PatternScale1v","_PatternScale2u","_PatternScale2v","_PatternScale3u","_PatternScale3v"};
        private static int GeneratorStamp(ClothingColorMaskBinding binding)
        { return GeneratorStateStamp(binding.Creator, binding.Base); }
        private static int GeneratorStateStamp(Material material, Texture main)
        {
            int hash = main ? main.GetInstanceID() : 0;
            if (!material) return hash;
            unchecked
            {
                foreach (string name in MakerColors) if (material.HasProperty(name)) hash = hash * 31 + material.GetColor(name).GetHashCode();
                foreach (string name in MakerTextures) if (material.HasProperty(name))
                {
                    Texture tex = material.GetTexture(name);
                    hash = hash * 31 + (tex ? tex.GetInstanceID() : 0);
                    hash = hash * 31 + material.GetTextureScale(name).GetHashCode();
                    hash = hash * 31 + material.GetTextureOffset(name).GetHashCode();
                }
                foreach (string name in MakerFloats) if (material.HasProperty(name)) hash = hash * 31 + material.GetFloat(name).GetHashCode();
            }
            return hash;
        }

        private void RenderClothingMaskPreview(Texture mask)
        {
            mask = PlacementSource(mask);
            if (!mask || !previewMaterial) return;
            var binding = ResolveClothingMask();
            if (binding == null)
                throw new InvalidOperationException("The clothing Color mask source is no longer available. Choose the garment again.");
            if (binding.IsMaterialMask)
            {
                BindLiveTexture("_ColorMask", mask);
                return;
            }
            if (!binding.CanPreview(originalMaterial) || !binding.Base)
            {
                if (originalMaterial && previewMaterial.HasProperty("_MainTex"))
                    BindLiveTexture("_MainTex", originalMaterial.GetTexture("_MainTex"));
                return;
            }
            if (drawnMaskBinding != binding || !clothingMaskPreviewRt || clothingMaskPreviewRt.width != binding.Output.width ||
                clothingMaskPreviewRt.height != binding.Output.height)
            {
                if (clothingMaskPreviewRt && originalMaterial && previewMaterial)
                {
                    // Another tool can retain a copy of the displayed material
                    // while the game's generator changes resolution.
                    foreach (Material candidate in Resources.FindObjectsOfTypeAll<Material>())
                        if (candidate != previewMaterial && candidate && candidate.HasProperty("_MainTex") &&
                            candidate.GetTexture("_MainTex") == clothingMaskPreviewRt)
                            candidate.SetTexture("_MainTex", originalMaterial.GetTexture("_MainTex"));
                    BindLiveTexture("_MainTex", originalMaterial.GetTexture("_MainTex"));
                }
                ReleaseClothingMaskPreview();
                drawnMaskBinding = binding;
                clothingMaskPreviewMaterial = new Material(binding.Creator);
                clothingMaskPreviewMaterial.hideFlags = HideFlags.HideAndDontSave;
                clothingMaskPreviewRt = CreateClothingMaskImage(binding.Output);
            }
            if (Time.realtimeSinceStartup >= nextGeneratorCheck)
            {
                int current = GeneratorStamp(binding);
                if (current != generatorStamp) maskOutputDirty = true;
                generatorStamp = current; nextGeneratorCheck = Time.realtimeSinceStartup + .2f;
            }
            if ((maskOutputDirty || mask != lastMaskInput) && maskDrawFrame != Time.frameCount)
            {
                BlitClothingMask(binding, clothingMaskPreviewMaterial, mask, clothingMaskPreviewRt);
                lastMaskInput = mask; maskOutputDirty = false; maskDrawFrame = Time.frameCount;
            }
            BindLiveTexture("_MainTex", clothingMaskPreviewRt);
        }

        private static RenderTexture CreateClothingMaskImage(RenderTexture reference)
        {
            var result = new RenderTexture(reference.width, reference.height, 0, reference.format,
                reference.sRGB ? RenderTextureReadWrite.sRGB : RenderTextureReadWrite.Linear);
            result.name = "CF private clothing color preview"; result.hideFlags = HideFlags.HideAndDontSave;
            result.wrapMode = reference.wrapMode; result.filterMode = reference.filterMode; result.useMipMap = reference.useMipMap;
            if (result.Create()) return result;
            UnityEngine.Object.Destroy(result);
            throw new InvalidOperationException("Could not allocate the garment color preview.");
        }

        private static void BlitClothingMask(ClothingColorMaskBinding binding, Material copy, Texture input, RenderTexture output)
        {
            RenderTexture previous = RenderTexture.active;
            bool srgb = GL.sRGBWrite;
            try
            {
                copy.CopyPropertiesFromMaterial(binding.Creator);
                copy.SetTexture("_ColorMask", input);
                GL.sRGBWrite = true;
                Graphics.Blit(binding.Base, output, copy, 0);
            }
            finally { GL.sRGBWrite = srgb; RenderTexture.active = previous; }
        }

        private void ReleaseClothingMaskPreview()
        {
            if (clothingMaskPreviewRt) UnityEngine.Object.Destroy(clothingMaskPreviewRt);
            if (clothingMaskPreviewMaterial) UnityEngine.Object.Destroy(clothingMaskPreviewMaterial);
            clothingMaskPreviewRt = null; clothingMaskPreviewMaterial = null; drawnMaskBinding = null;
            lastMaskInput = null; maskDrawFrame = -1; nextGeneratorCheck = 0; maskOutputDirty = true;
        }
    }
}
