using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class ProjectItem
        {
            internal Transform Root;
            internal string Key, Name;
            internal int Slot;
            internal bool Accessory, Character;
        }

        // Sideloader renumbers modded items at runtime. Its public lookup returns
        // the zipmod GUID and original list slot. Keep it an optional dependency.
        private static readonly Type ProjectResolver = Type.GetType("Sideloader.AutoResolver.UniversalAutoResolver, "+PaintGameTarget.Sideloader, false);
        private static readonly MethodInfo ProjectResolve = ProjectResolver == null ? null :
            ProjectResolver.GetMethod("TryGetResolutionInfo", new[] { typeof(ChaListDefine.CategoryNo), typeof(int) });

        // Maker labels may be translated after the game looks up the catalog
        // entry. Read an already available translation without queuing any work.
        private static class ProjectLabels
        {
            private static readonly Type Api=Type.GetType("XUnity.AutoTranslator.Plugin.Core.AutoTranslator, XUnity.AutoTranslator.Plugin.Core",false);
            private static readonly PropertyInfo Current=Api==null?null:Api.GetProperty("Default");
            private static readonly MethodInfo TryTranslate=Current==null?null:Current.PropertyType.GetMethod(
                "TryTranslate",new[]{typeof(string),typeof(string).MakeByRefType()});

            internal static string Display(string catalogName)
            {
                if(TryTranslate==null || String.IsNullOrEmpty(catalogName))return catalogName;
                try
                {
                    object service=Current.GetValue(null,null);
                    object[] args={catalogName,null};
                    if(service!=null && (bool)TryTranslate.Invoke(service,args) && !String.IsNullOrEmpty(args[1] as string)) return (string)args[1];
                }
                catch(TargetInvocationException) { /* Optional translator is unavailable. */ }
                return catalogName;
            }
        }

        private static string ProjectAssetKey(ListInfoBase info, string kind)
        {
            if (info == null) return null;
            string category = info.Category.ToString(CultureInfo.InvariantCulture);
            if (ProjectResolve != null)
            {
                object mod = ProjectResolve.Invoke(null, new object[] { (ChaListDefine.CategoryNo)info.Category, info.Id });
                if (mod != null)
                {
                    Type t = mod.GetType();
                    var guid = t.GetProperty("GUID");
                    var slot = t.GetProperty("Slot");
                    if (guid != null && slot != null)
                    {
                        string id = guid.GetValue(mod, null) as string;
                        if (!String.IsNullOrEmpty(id))
                            return kind + ":mod:" + category + ":" + id + ":" + Convert.ToString(slot.GetValue(mod,null),CultureInfo.InvariantCulture);
                    }
                }
            }
            return kind + ":catalog:" + category + ":" + info.Id.ToString(CultureInfo.InvariantCulture)
                + ":" + info.GetInfo(ChaListDefine.KeyType.MainAB) + ":" + info.GetInfo(ChaListDefine.KeyType.MainData);
        }

        private static string ProjectSegment(Transform node)
        {
            int ordinal = 0;
            Transform parent = node.parent;
            if (parent)
                for (int i=0; i<parent.childCount; ++i)
                {
                    Transform child = parent.GetChild(i);
                    if (child == node) break;
                    if (child.name == node.name) ordinal++;
                }
            return node.name.Length.ToString(CultureInfo.InvariantCulture) + ":" + node.name + "#" + ordinal.ToString(CultureInfo.InvariantCulture);
        }

        private static string ProjectPath(Transform root, Renderer piece)
        {
            var names = new List<string>();
            for (Transform t=piece.transform; t && t!=root; t=t.parent)
                names.Add(ProjectSegment(t));
            names.Reverse();
            int component = Array.IndexOf(piece.GetComponents<Renderer>(), piece);
            return String.Join("/",names.ToArray()) + "@" + component.ToString(CultureInfo.InvariantCulture);
        }

        private static string ProjectDigest(byte[] bytes, int length)
        {
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(bytes,0,length)).Replace("-","");
        }

        private static string ProjectKey(params string[] components)
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                foreach(string component in components) writer.Write(component ?? "");
                writer.Flush();
                return ProjectDigest(stream.GetBuffer(),(int)stream.Length);
            }
        }

        private string ProjectCharacterKey()
        {
            var card = character ? character.chaFile : null;
            // Without an identifiable loaded card, ask before applying body paint.
            if (card == null || String.IsNullOrEmpty(card.charaFileName) || card.pngData == null || card.pngData.Length == 0) return "";
            return ProjectKey(card.charaFileName, ProjectDigest(card.pngData,card.pngData.Length));
        }

        private static bool IsFaceOrBodyTexture(TextureProjectEntry entry)
        {
            return entry.IsCharacter && (entry.ItemKey == "character:Face" || entry.ItemKey == "character:Body");
        }

        // Call after the renderer, material and UV layout have passed the compatibility checks.
        private static bool ProjectCharacterMatches(TextureProjectEntry saved, string cardKey, string characterName)
        {
            if (!String.IsNullOrEmpty(saved.CharacterKey) && !String.IsNullOrEmpty(cardKey))
                return saved.CharacterKey == cardKey;
            return IsFaceOrBodyTexture(saved) && !String.IsNullOrEmpty(saved.CharacterName) && saved.CharacterName.Trim().Length > 0 &&
                String.Equals(saved.CharacterName, characterName, StringComparison.Ordinal);
        }

        private static int ProjectRootSlot(GameObject[] roots, Transform node)
        {
            if (roots != null)
                for (int i=0;i<roots.Length;i++)
                    if (roots[i] && roots[i].transform == node) return i;
            return -1;
        }

        private readonly Dictionary<Transform,int> extendedAccessorySlots=new Dictionary<Transform,int>();

        // KKAPI returns entries in Maker order, including null entries for empty
        // slots. Never compact this sequence: the saved slot number identifies
        // which copy the user edited when two accessories use the same asset.
        private long WorkAccessoryFingerprint(long hash)
        {
            extendedAccessorySlots.Clear();
            int index=0;
            var native=character.objAccessory;
            foreach(var root in KKAPI.Maker.AccessoriesApi.GetAccessoryObjects(character))
            {
                if(root && (native==null || index>=native.Length || native[index]!=root))
                    extendedAccessorySlots[root.transform]=index;
                hash=unchecked(hash*31+(root?root.GetInstanceID():0));
                index++;
            }
            return hash;
        }

        private int ProjectAccessorySlot(Transform node)
        {
            int extra;
            return extendedAccessorySlots.TryGetValue(node,out extra)?extra:ProjectRootSlot(character.objAccessory,node);
        }

        private static ProjectItem MakeProjectItem(Transform root, int slot, ListInfoBase[] items, string kind, bool characterPart)
        {
            ListInfoBase info = items!=null && slot<items.Length ? items[slot] : null;
            if (info==null)
            {
                var component=root.GetComponent<ListInfoComponent>();
                if(component) info=component.data;
            }
            string name = info == null ? null : info.Name;
            string key = ProjectAssetKey(info,kind);
            return new ProjectItem { Root=root, Slot=slot, Accessory=kind=="accessory", Character=characterPart,
                Name=String.IsNullOrEmpty(name)||name=="0"?root.name:name, Key=key };
        }

        private ProjectItem ProjectOwner(Renderer piece)
        {
            return piece ? ProjectOwnerAt(piece.transform) : null;
        }

        private ProjectItem ProjectOwnerAt(Transform node)
        {
            if (studioItem != null) return OwnsPaintTransform(node) ? studioOwner : null;
            if (!character || !node || !node.IsChildOf(character.transform)) return null;
            for (Transform t=node; t && t!=character.transform; t=t.parent)
            {
                int i=ProjectAccessorySlot(t);
                if (i>=0) return MakeProjectItem(t,i,character.infoAccessory,"accessory",false);
                i=ProjectRootSlot(character.objParts,t);
                if (i>=0)
                {
                    var sub=MakeProjectItem(t,i,character.infoParts,"clothing part",false);
                    // A sailor collar, for example, belongs to the equipped top as well.
                    var tops = character.infoClothes;
                    if(sub.Key!=null && tops!=null && tops.Length!=0 && tops[0]!=null)
                    {
                        sub.Key=ProjectKey(ProjectAssetKey(tops[0],"clothing"),sub.Key);
                        sub.Name=tops[0].Name+" / "+sub.Name;
                    }
                    return sub;
                }
                i=ProjectRootSlot(character.objClothes,t);
                if (i>=0) return MakeProjectItem(t,i,character.infoClothes,"clothing",false);
                i=ProjectRootSlot(character.objHair,t);
                if (i>=0) return MakeProjectItem(t,i,character.infoHair,"hair",true);
            }
            Transform root=character.transform;
            string group="Character";
            if (character.objHead && node.IsChildOf(character.objHead.transform)) {root=character.objHead.transform; group="Face";}
            else if (character.objBody && node.IsChildOf(character.objBody.transform)) {root=character.objBody.transform; group="Body";}
            return new ProjectItem {Root=root, Name=group, Key="character:"+group, Slot=-1, Character=true};
        }

        // Hash texture coordinates and the painted submesh's indices. Positions
        // and blendshape/bone values deliberately do not identify a UV layout.
        private static string ProjectGeometry(Mesh mesh, int slot)
        {
            if (!mesh) return "";
            return HashProjectGeometry(mesh, slot, mesh.uv, mesh.uv2);
        }

        private static string HashProjectGeometry(Mesh mesh, int slot, Vector2[] primary, Vector2[] secondary)
        {
            int submesh=PaintingMeshIdentity.SubmeshForMaterial(mesh,slot);
            if (submesh<0 || primary==null || primary.Length!=mesh.vertexCount || mesh.GetTopology(submesh)!=MeshTopology.Triangles) return "";
            using (var stream=new MemoryStream())
            using (var writer=new BinaryWriter(stream))
            {
                writer.Write(primary.Length);
                for(int i=0;i<primary.Length;i++){writer.Write(primary[i].x);writer.Write(primary[i].y);}
                writer.Write(secondary==null?0:secondary.Length);
                if (secondary!=null) for(int i=0;i<secondary.Length;i++){writer.Write(secondary[i].x);writer.Write(secondary[i].y);}
                var indices=mesh.GetTriangles(submesh);
                writer.Write(indices.Length);
                foreach(int index in indices) writer.Write(index);
                writer.Flush();
                return ProjectDigest(stream.GetBuffer(),(int)stream.Length);
            }
        }

        private TextureProjectEntry DescribeProjectTarget(Renderer piece,int slot,Material mat,string property,string textureLabel)
        {
            ProjectItem owner=ProjectOwner(piece);
            var mesh=piece ? ClothingUvController.MeshForRenderer(piece) : null;
            if (owner==null || !mat || !mesh) throw new InvalidOperationException("The painting target is no longer equipped.");
            if(owner.Key==null)throw new InvalidOperationException("Maker has not identified this item's catalog entry yet. Refresh the painting targets and try again.");
            var uv = activeUvLayouts == null ? null : activeUvLayouts.For(UvController, piece, mesh);
            string geometry = uv == null ? ProjectGeometry(mesh, slot) : HashProjectGeometry(mesh, slot, uv.OriginalPrimary, uv.OriginalSecondary);
            if (geometry.Length==0) throw new InvalidOperationException("The UV layout for this material slot could not be verified.");
            int count=0;
            foreach(var r in owner.Root.GetComponentsInChildren<Renderer>(true))
                if ((studioItem == null || OwnsPaintTransform(r.transform)) && ClothingUvController.MeshForRenderer(r) && !IsProjectGuide(r,owner.Root)) count++;
            var e=new TextureProjectEntry { ItemKey=owner.Key, ItemSlot=owner.Slot, IsAccessory=owner.Accessory, IsCharacter=owner.Character,
                Garment=ProjectLabels.Display(owner.Name), Mesh=piece.name, MeshPath=ProjectPath(owner.Root,piece), VertexCount=mesh.vertexCount, Geometry=geometry,
                MeshCount=count, Slot=slot, Material=CleanMultiMaterialName(mat.name), Property=property, TextureLabel=textureLabel,
                CharacterKey=owner.Character ? ProjectCharacterKey() : "",
                CharacterName=ProjectCharacterName(), BodyName=owner.Character ? ProjectBodyName() : "" }; // By Claude (0.43.34)
            e.Key=ProjectKey(e.ItemKey, e.CharacterKey, e.IsAccessory?e.ItemSlot.ToString(CultureInfo.InvariantCulture):"",
                e.MeshPath,e.Slot.ToString(CultureInfo.InvariantCulture),e.Material,e.Property,e.Geometry);
            return e;
        }

        private static bool IsProjectGuide(Renderer r,Transform root)
        {
            for(Transform t=r.transform;t;t=t.parent)
            {
                if(t.name.StartsWith("Highlight_",StringComparison.OrdinalIgnoreCase) || t.name.StartsWith("CF Highlight",StringComparison.OrdinalIgnoreCase)) return true;
                if(t==root)break;
            }
            return false;
        }

        private bool EquippedForProjectExport(Renderer piece,int slot,string expectedItemKey,string expectedMaterial)
        {
            // ProjectOwner checks current clothing/accessory roots. A replaced renderer
            // can linger under the character; a hidden but equipped one is still valid.
            var owner = ProjectOwner(piece);
            if(owner==null || owner.Key!=expectedItemKey || slot<0)return false;
            var material=MultiOriginalMaterial(piece,slot);
            return material && CleanMultiMaterialName(material.name)==expectedMaterial;
        }

        private List<Renderer> FindProjectTargets(TextureProjectEntry saved,out string status)
        { return FindProjectTargetsOnLayout(saved, out status, activeUvLayouts); }

        private List<Renderer> FindProjectTargetsOnLayout(TextureProjectEntry saved, out string status, ProjectUvLayouts layouts)
        {
            var matches=new List<Renderer>();
            status="Missing";
            if(!PaintRoot || saved==null) return matches;
            // Include disabled clothing states. Only actual item identity is used
            // for matching; names supplied by Maker/translators are for display.
            foreach(var t in targets)
            {
                Renderer r=t.Renderer;
                if(!r)continue;
                ProjectItem owner=ProjectOwner(r);
                if(owner==null || owner.Key!=saved.ItemKey)continue;
                status="Mesh changed";
                if(ProjectPath(owner.Root,r)!=saved.MeshPath) continue;
                Mesh mesh=ClothingUvController.MeshForRenderer(r);
                if (!mesh || mesh.vertexCount!=saved.VertexCount)continue;
                Material mat=MultiOriginalMaterial(r,saved.Slot);
                if(!mat || CleanMultiMaterialName(mat.name)!=saved.Material)continue;
                if(!mat.HasProperty(saved.Property))
                {
                    if(saved.Property!=ClothingMaskProperty)continue;
                    var mask=ClothingColorMaskBinding.Find(character,r,saved.Slot,mat);
                    if(mask==null || !mask.CanEdit)continue;
                }
                try
                {
                    if (ProjectGeometry(mesh, saved.Slot) == saved.Geometry) { matches.Add(r); continue; }
                    // A live project UV move can temporarily hide the exact mesh
                    // layout on which the saved edition was painted.
                    if(layouts!=null && layouts.Reloading)
                    {
                        Mesh original=ClothingUvController.OriginalMeshFor(character,r);
                        if(original && original!=mesh && ProjectGeometry(original,saved.Slot)==saved.Geometry)
                        { matches.Add(r); continue; }
                    }
                    var uv = layouts == null ? null : layouts.For(UvController, r, mesh);
                    if (uv != null && (
                        HashProjectGeometry(mesh, saved.Slot, uv.SavedPrimary, uv.SavedSecondary) == saved.Geometry ||
                        HashProjectGeometry(mesh, saved.Slot, uv.OriginalPrimary, uv.OriginalSecondary) == saved.Geometry))
                        matches.Add(r);
                }
                catch (UnityException) { /* An unreadable mesh cannot verify its UV layout. */ }
            }
            if(matches.Count==0) return matches;
            if(matches.Count>1) status="Choose accessory";
            else if(saved.IsCharacter && !ProjectCharacterMatches(saved, ProjectCharacterKey(), ProjectCharacterName())) status="Confirm character";
            else status="Equipped";
            return matches;
        }

        internal string ProjectCandidateLabel(Renderer piece)
        {
            ProjectItem owner=ProjectOwner(piece);
            if(owner==null)return "Unavailable";
            return ProjectLabels.Display(owner.Name)+(owner.Accessory?" · Accessory slot "+(owner.Slot+1).ToString(CultureInfo.InvariantCulture):"")+" · "+piece.name;
        }
    }
}
