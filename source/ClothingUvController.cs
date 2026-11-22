using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using ExtensibleSaveFormat;
using KKAPI;
using KKAPI.Chara;
using UnityEngine;

namespace ClothingFitPreview
{
    // KKAPI attaches clothes extended data to the actual coordinate's clothes.
    // Its card/coordinate load, copy and save hooks transfer this data together
    // with the outfit, including when Maker loads only selected card sections.
    // Body and face UV edits use KKAPI's body and face sections instead: they
    // belong to the character, not an outfit, and follow Maker's Body and Face
    // load toggles.
    internal enum CharacterUvPart { None, Body, Face }

    public sealed partial class ClothingUvController : CharaCustomFunctionController
    {
        internal const string DataId = "codex.clothingfit.outfituv";
        private const int Format = 1;
        private const string BodyPartPrefix = "body|", FacePartPrefix = "face|";
        private static readonly CharacterUvPart[] CharacterParts = { CharacterUvPart.Body, CharacterUvPart.Face };
        private sealed class Binding
        {
            internal Renderer Renderer;
            internal Mesh Source, Copy;
            internal string Key;
            internal byte[] First, Second;
            internal byte[] Third; // By Claude (0.46.0): painted normals ("N" entry)
            internal Vector4[] Tangents; // reused while normals are painted
            internal float PreviewUntil; // By Claude (0.47.3): a normals stroke is shown live on Copy (expires)
        }

        private readonly Dictionary<Renderer, Binding> active = new Dictionary<Renderer, Binding>();
        private readonly List<Binding> detached = new List<Binding>();
        private float nextScan;
        private PluginData lastData, lastBodyData, lastFaceData;
        private int lastOutfit = -1;
        private readonly Dictionary<Renderer, Mesh> checkedMesh = new Dictionary<Renderer, Mesh>();
        private readonly Dictionary<Renderer, string> checkedKey = new Dictionary<Renderer, string>();

        internal static Mesh MeshForRenderer(Renderer renderer)
        {
            var skin = renderer as SkinnedMeshRenderer;
            if (skin) return skin.sharedMesh;
            var filter = renderer is MeshRenderer ? renderer.GetComponent<MeshFilter>() : null;
            return filter ? filter.sharedMesh : null;
        }

        private static void Assign(Renderer renderer, Mesh mesh)
        {
            var skin = renderer as SkinnedMeshRenderer;
            if (skin)
            {
                // Both meshes have the same geometry and blendshape ordering.
                // Some Unity builds reset weights/bounds when swapping a mesh.
                Bounds bounds=skin.localBounds;
                int count=skin.sharedMesh && mesh ? Math.Min(skin.sharedMesh.blendShapeCount,mesh.blendShapeCount) : 0;
                var weights=new float[count];
                for(int i=0;i<count;i++)weights[i]=skin.GetBlendShapeWeight(i);
                skin.sharedMesh=mesh;
                for(int i=0;i<count;i++)skin.SetBlendShapeWeight(i,weights[i]);
                skin.localBounds=bounds;
            }
            else renderer.GetComponent<MeshFilter>().sharedMesh = mesh;
        }

        private static int Slot(ChaControl character, Renderer renderer)
        {
            if (!character || !renderer || character.objClothes == null || !renderer.transform.IsChildOf(character.transform)) return -1;
            for (Transform t=renderer.transform; t && t!=character.transform; t=t.parent)
            {
                if (t.name.StartsWith("Highlight_", StringComparison.OrdinalIgnoreCase) ||
                    t.name.StartsWith("CF Highlight", StringComparison.OrdinalIgnoreCase)) return -1;
                for (int i=0;i<character.objClothes.Length;i++)
                    if (character.objClothes[i] && t==character.objClothes[i].transform) return i;
            }
            return -1;
        }

        // A mesh of the loaded body or face object itself. Clothing, accessories,
        // hair and our own highlight copies never count, even when another
        // plugin has parented them below the body or head hierarchy.
        private static bool CharacterPiece(ChaControl character, Renderer renderer, GameObject root)
        {
            if (!character || !renderer || !root) return false;
            Transform node=renderer.transform;
            if (!node.IsChildOf(root.transform) || !node.IsChildOf(character.transform)) return false;
            for (Transform t=node; t && t!=character.transform; t=t.parent)
                if (t.name.StartsWith("Highlight_", StringComparison.OrdinalIgnoreCase) ||
                    t.name.StartsWith("CF Highlight", StringComparison.OrdinalIgnoreCase)) return false;
            if (Slot(character, renderer)>=0) return false;
            foreach (Transform fit in RuntimeGuards.FitRoots(character)) if (node.IsChildOf(fit)) return false;
            if (character.objHair != null)
                foreach (GameObject hair in character.objHair) if (hair && node.IsChildOf(hair.transform)) return false;
            return true;
        }

        internal static bool IsBodyPiece(ChaControl character, Renderer renderer)
        {
            if (!character || !CharacterPiece(character, renderer, character.objBody)) return false;
            return !(character.objHead && renderer.transform.IsChildOf(character.objHead.transform));
        }

        internal static bool IsFacePiece(ChaControl character, Renderer renderer)
        {
            return character && CharacterPiece(character, renderer, character.objHead);
        }

        internal static CharacterUvPart PartOf(ChaControl character, Renderer renderer)
        {
            if (IsFacePiece(character, renderer)) return CharacterUvPart.Face;
            if (IsBodyPiece(character, renderer)) return CharacterUvPart.Body;
            return CharacterUvPart.None;
        }

        private static GameObject PartRoot(ChaControl character, CharacterUvPart part)
        {
            return part==CharacterUvPart.Face ? character.objHead : part==CharacterUvPart.Body ? character.objBody : null;
        }

        // The body or head asset name separates uncensors and head types; the
        // topology hash added by callers rejects any mesh whose triangles differ.
        private static string PartRendererKey(ChaControl character, Renderer renderer, CharacterUvPart part)
        {
            GameObject root=PartRoot(character, part);
            string name=root.name;
            string prefix=(part==CharacterUvPart.Face?FacePartPrefix:BodyPartPrefix)+
                name.Length.ToString(CultureInfo.InvariantCulture)+":"+name+"|";
            return RendererKey(character,root.transform,renderer,prefix);
        }

        private PluginData GetPartData(CharacterUvPart part)
        {
            return part==CharacterUvPart.Face ? GetFaceExtData() : GetBodyExtData();
        }

        private void SetPartData(CharacterUvPart part, PluginData data)
        {
            if (part==CharacterUvPart.Face) SetFaceExtData(data); else SetBodyExtData(data);
        }

        private static bool TemporaryFit(Mesh mesh)
        {
            return mesh.name.IndexOf(" [Clothing Fit ", StringComparison.OrdinalIgnoreCase)>=0;
        }

        internal static bool CanEdit(ChaControl character, Renderer renderer, out string reason)
        {
            reason=null;
            CharacterUvPart part=PartOf(character, renderer);
            if (part==CharacterUvPart.None && Slot(character, renderer)<0) reason="UV edits are saved with clothing, the body or the face. Choose one of their meshes.";
            else
            {
                Mesh mesh=MeshForRenderer(renderer);
                string piece=part==CharacterUvPart.Face?"face":part==CharacterUvPart.Body?"body":"clothing";
                if (!mesh || !mesh.isReadable) reason="This "+piece+" mesh has no readable UV data.";
                else if (TemporaryFit(mesh)) reason="Finish or discard the clothing fit preview before editing its UVs.";
                else if (!character.GetComponent<ClothingUvController>()) reason="The character's UV editor is still loading.";
            }
            return reason==null;
        }

        // The source mesh behind our private UV copy, so features that need the
        // game's own layout (for example body-region protection) ignore edits.
        internal static Mesh OriginalMeshFor(ChaControl character, Renderer renderer)
        {
            Mesh visible=MeshForRenderer(renderer);
            var controller=character?character.GetComponent<ClothingUvController>():null;
            Binding binding;
            if (controller && renderer && controller.active.TryGetValue(renderer,out binding) && binding.Copy==visible && binding.Source)
                return binding.Source;
            return visible;
        }

        // Asset identity and renderer path avoid confusing two garments with
        // identically named meshes. Same-name sibling indices are stable when
        // unrelated accessory objects are added to the hierarchy.
        private static string PartKey(ChaControl character, int slot)
        {
            var clothes=character.nowCoordinate.clothes;
            if (clothes==null || slot>=clothes.parts.Length || clothes.parts[slot]==null) return null;
            var infos=character.infoClothes;
            var info=infos!=null && slot<infos.Length ? infos[slot] : null;
            return slot.ToString(CultureInfo.InvariantCulture)+"|"+AssetKey(info,clothes.parts[slot].id)+"|";
        }

        private static string AssetKey(ListInfoBase info,int fallback)
        {
            string bundle=info==null?null:info.GetInfo(ChaListDefine.KeyType.MainAB);
            string asset=info==null?null:info.GetInfo(ChaListDefine.KeyType.MainData);
            string id=string.IsNullOrEmpty(bundle) || bundle=="0" || string.IsNullOrEmpty(asset) || asset=="0"
                ? "id:"+fallback.ToString(CultureInfo.InvariantCulture)
                : bundle.Length.ToString(CultureInfo.InvariantCulture)+":"+bundle+asset;
            return id.Length.ToString(CultureInfo.InvariantCulture)+":"+id;
        }

        private static string RendererKey(ChaControl character, Transform root, Renderer renderer, string partKey, bool includeClothingPart = true)
        {
            var path=new Stack<Transform>();
            for (var t=renderer.transform;t && t!=root;t=t.parent) path.Push(t);
            var key=new StringBuilder(partKey);
            var subparts=includeClothingPart ? character.objParts : null;
            if(subparts!=null)
            {
                for(int i=0;i<subparts.Length;i++)
                {
                    if(!subparts[i] || !renderer.transform.IsChildOf(subparts[i].transform))continue;
                    var info=character.infoParts!=null && i<character.infoParts.Length ? character.infoParts[i] : null;
                    var ids=character.nowCoordinate.clothes.subPartsId;
                    key.Append("sub").Append(i.ToString(CultureInfo.InvariantCulture)).Append(':')
                        .Append(AssetKey(info,ids!=null && i<ids.Length?ids[i]:-1)).Append('|');
                    break;
                }
            }
            foreach(var t in path)
            {
                int duplicate=0;
                for(int i=0;i<t.parent.childCount;i++)
                {
                    var other=t.parent.GetChild(i);
                    if(other==t)break;
                    if(other.name==t.name)duplicate++;
                }
                key.Append(t.name.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(t.name)
                    .Append('#').Append(duplicate.ToString(CultureInfo.InvariantCulture)).Append('/');
            }
            return key.Append('@').Append(Array.IndexOf(renderer.GetComponents<Renderer>(),renderer)
                .ToString(CultureInfo.InvariantCulture)).Append('|').ToString();
        }

        private static byte[] Patch(PluginData data, string key)
        {
            object bytes;
            return data!=null && data.version==Format && data.data.TryGetValue(key,out bytes) ? bytes as byte[] : null;
        }

        private static PluginData WithPatch(PluginData from, string key, byte[] patch)
        {
            if(from!=null && from.version!=Format)
                throw new InvalidOperationException("These UV edits were saved by a different Clothing Fit version.");
            var result=new PluginData {version=Format};
            if(from!=null)foreach(var entry in from.data)result.data[entry.Key]=entry.Value;
            if(patch==null)result.data.Remove(key); else result.data[key]=patch;
            return result.data.Count==0?null:result;
        }

        internal static void Commit(ChaControl character, Renderer renderer, int channel, Vector2[] edited)
        {
            string reason;
            if(!CanEdit(character,renderer,out reason))throw new InvalidOperationException(reason);
            if(channel!=0 && channel!=1)throw new InvalidOperationException("Choose Primary or Secondary UVs.");
            character.GetComponent<ClothingUvController>().Commit(renderer,channel,edited);
        }

        private void Commit(Renderer renderer,int channel,Vector2[] edited)
        {
            CharacterUvPart characterPart=PartOf(ChaControl,renderer);
            if(characterPart!=CharacterUvPart.None){CommitPart(renderer,characterPart,channel,edited);return;}
            int slot=Slot(ChaControl,renderer), outfit=ChaControl.fileStatus.coordinateType;
            string part=PartKey(ChaControl,slot);
            if(part==null)throw new InvalidOperationException("Wait for the clothing to finish loading.");
            Mesh source=SourceForEdit(renderer);
            string path=RendererKey(ChaControl,ChaControl.objClothes[slot].transform,renderer,part);
            string key=path+PaintingMeshIdentity.Topology(source)+"|";
            string channelKey=key+channel;
            var oldCurrent=GetClothesExtData(-1);
            RememberLoadedOutfit(outfit,oldCurrent);
            byte[] bytes=EncodeEdit(source,Patch(oldCurrent,channelKey),channel,edited);
            var newCurrent=WithPatch(oldCurrent,channelKey,bytes);
            // nowCoordinate and chaFile.coordinate are distinct in Koikatsu.
            // Update both at commit so switching away or saving a card directly
            // keeps this edit; preserve unrelated patches in each copy.
            var oldStored=GetClothesExtData(outfit);
            var newStored=WithPatch(oldStored,channelKey,bytes);
            SetClothesExtData(newCurrent,-1);
            try
            {
                SetClothesExtData(newStored,outfit);
                Apply(renderer,path,newCurrent,true);
            }
            catch
            {
                SetClothesExtData(oldCurrent,-1);
                SetClothesExtData(oldStored,outfit);
                Apply(renderer,path,oldCurrent,true);
                throw;
            }
            nextScan=0;
        }

        // Body and face edits have one stored copy each: KKAPI saves those sections
        // with the character card or Studio scene, independent of the outfit.
        private void CommitPart(Renderer renderer,CharacterUvPart part,int channel,Vector2[] edited)
        {
            Mesh source=SourceForEdit(renderer);
            string path=PartRendererKey(ChaControl,renderer,part);
            string channelKey=path+PaintingMeshIdentity.Topology(source)+"|"+channel;
            var oldData=GetPartData(part);
            RememberLoadedPart(part,oldData);
            byte[] bytes=EncodeEdit(source,Patch(oldData,channelKey),channel,edited);
            var newData=WithPatch(oldData,channelKey,bytes);
            SetPartData(part,newData);
            try { Apply(renderer,path,newData,true); }
            catch
            {
                SetPartData(part,oldData);
                Apply(renderer,path,oldData,true);
                throw;
            }
            nextScan=0;
        }

        private Mesh SourceForEdit(Renderer renderer)
        {
            Mesh visible=MeshForRenderer(renderer);
            Binding owned; active.TryGetValue(renderer,out owned);
            return owned!=null && owned.Copy==visible ? owned.Source : visible;
        }

        private static byte[] EncodeEdit(Mesh source,byte[] previous,int channel,Vector2[] edited)
        {
            Vector2[] baseline=channel==0?source.uv:source.uv2;
            if(baseline.Length==0 || baseline.Length!=source.vertexCount)
                throw new InvalidOperationException("This mesh has no data for the chosen UV channel.");
            if(previous!=null && !ClothingUvPatch.TryApply(previous,baseline,true,out baseline))
                throw new InvalidOperationException("The original UV layout has changed. Reopen the mesh before editing its saved UVs.");
            return ClothingUvPatch.Encode(baseline,edited);
        }

        private void Apply(Renderer renderer,string path,PluginData data,bool force)
        {
            Mesh visible=MeshForRenderer(renderer);
            if(!visible || !visible.isReadable || TemporaryFit(visible)) return;
            Binding binding; active.TryGetValue(renderer,out binding);
            if(binding!=null && visible!=binding.Source && visible!=binding.Copy)
            {
                // The other plugin may still be holding our mesh for restoration.
                // Keep it valid until its renderer goes away.
                detached.Add(binding); active.Remove(renderer);binding=null;
            }
            Mesh source=binding==null?visible:binding.Source;
            string key=path+PaintingMeshIdentity.Topology(source)+"|";
            byte[] first=Patch(data,key+"0"),second=Patch(data,key+"1");
            byte[] third=Patch(data,key+"N"); // By Claude (0.46.0): painted normals
            if(first==null && second==null && third==null)
            {
                if(binding!=null)Release(renderer,binding);
                return;
            }
            // By Claude (0.47.3): compared by content. Reading the card data back gives fresh
            // copies each time, so comparing references made this re-apply the saved edits every
            // 0.55 s, which also wiped a live normals stroke for one frame (the flicker).
            if(!force && binding!=null && binding.Copy==visible && binding.Key==key &&
                SameBytes(binding.First,first) && SameBytes(binding.Second,second) && SameBytes(binding.Third,third))return;
            // A normals stroke being shown live is saved when it ends; don't overwrite it meanwhile.
            if(!force && binding!=null && binding.Copy==visible && Time.unscaledTime<binding.PreviewUntil)return;
            Vector2[] u=first!=null || (binding!=null && binding.First!=null)?source.uv:null, a=u;
            Vector2[] v=second!=null || (binding!=null && binding.Second!=null)?source.uv2:null, b=v;
            bool restoreNormals=third==null && binding!=null && (binding.Third!=null || binding.PreviewUntil>0);
            Vector3[] sourceNormals=third!=null || restoreNormals?source.normals:null, c=sourceNormals;
            if ((first!=null && !ClothingUvPatch.TryApply(first,u,false,out a)) ||
                (second!=null && !ClothingUvPatch.TryApply(second,v,false,out b)) ||
                (third!=null && !ClothingNormalPatch.TryApply(third,sourceNormals,out c)))
            {
                if(force)throw new InvalidOperationException("The saved UVs or normals belong to a different layout.");
                if(binding!=null)Release(renderer,binding);
                return;
            }
            if(binding==null)
            {
                var copy=UnityEngine.Object.Instantiate(source);
                try
                {
                    copy.name=source.name; copy.hideFlags=HideFlags.DontSave;
                    if(first!=null)copy.uv=a;
                    if(second!=null)copy.uv2=b;
                    if(third!=null)SetNormals(copy,source,c,null);
                    Assign(renderer,copy);
                }
                catch { UnityEngine.Object.Destroy(copy); throw; }
                binding=new Binding{Renderer=renderer,Source=source,Copy=copy};
                active.Add(renderer,binding);
            }
            else
            {
                if(first!=null || binding.First!=null)binding.Copy.uv=a;
                if(second!=null || binding.Second!=null)binding.Copy.uv2=b;
                if(third!=null)binding.Tangents=SetNormals(binding.Copy,source,c,binding.Tangents);
                else if(restoreNormals)
                {
                    binding.Copy.normals=sourceNormals;
                    binding.Copy.tangents=source.tangents;
                }
                if(visible!=binding.Copy)Assign(renderer,binding.Copy);
            }
            binding.Key=key;binding.First=first;binding.Second=second;binding.Third=third;binding.PreviewUntil=0;
        }

        private static bool SameBytes(byte[] a,byte[] b)
        {
            if(ReferenceEquals(a,b))return true;
            if(a==null||b==null||a.Length!=b.Length)return false;
            for(int i=0;i<a.Length;i++)if(a[i]!=b[i])return false;
            return true;
        }

        // By Claude (0.46.0): normals on our copy, with its tangents straightened to match.
        private static Vector4[] SetNormals(Mesh copy,Mesh source,Vector3[] normals,Vector4[] reuse)
        {
            copy.normals=normals;
            Vector4[] tangents=source.tangents;
            if(tangents.Length==normals.Length){reuse=ClothingNormalPatch.FollowNormals(tangents,normals,reuse);copy.tangents=reuse;}
            return reuse;
        }

        // ---- Painted vertex normals ----
        internal static bool CanEditNormals(ChaControl character, Renderer renderer, out string reason)
        {
            CharacterUvPart part;
            string path;
            return TryNormalEdit(character,renderer,out part,out path,out reason);
        }

        private static bool TryNormalEdit(ChaControl character, Renderer renderer, out CharacterUvPart part, out string path, out string reason)
        {
            reason=null;
            Mesh mesh=renderer?MeshForRenderer(renderer):null;
            if (!TryNormalTarget(character, renderer, out part, out path))
                reason="Choose a loaded body, face, clothing or accessory mesh to edit normals.";
            else if (!mesh || !mesh.isReadable) reason="This mesh has no readable data.";
            else if (TemporaryFit(mesh)) reason="Finish or discard the fit preview first.";
            else if (mesh.vertexCount==0 || mesh.normals.Length!=mesh.vertexCount) reason="This mesh has no normals.";
            else if (!character.GetComponent<ClothingUvController>()) reason="The character's mesh editor is still loading.";
            return reason==null;
        }

        // The resting-pose normals the game gave this mesh (before any painting).
        internal static Vector3[] OriginalNormals(ChaControl character, Renderer renderer)
        {
            Mesh source=OriginalMeshFor(character,renderer);
            return source?source.normals:null;
        }

        // Body and face belong to the character. Clothing and accessories belong to the outfit.
        internal static void CommitNormals(ChaControl character, Renderer renderer, Vector3[] edited)
        {
            CharacterUvPart part;
            string path,reason;
            if(!TryNormalEdit(character,renderer,out part,out path,out reason))throw new InvalidOperationException(reason);
            var controller=character.GetComponent<ClothingUvController>();
            if(part==CharacterUvPart.None)controller.CommitOutfitNormals(renderer,path,edited);
            else controller.CommitNormalsPart(renderer,part,path,edited);
        }

        private void CommitNormalsPart(Renderer renderer,CharacterUvPart part,string path,Vector3[] edited)
        {
            Mesh source=SourceForEdit(renderer);
            string key=path+PaintingMeshIdentity.Topology(source)+"|N";
            var oldData=GetPartData(part);
            RememberLoadedPart(part,oldData);
            byte[] bytes=ClothingNormalPatch.Encode(source.normals,edited);
            var newData=WithPatch(oldData,key,bytes);
            SetPartData(part,newData);
            try { Apply(renderer,path,newData,true); }
            catch
            {
                SetPartData(part,oldData);
                Apply(renderer,path,oldData,true);
                throw;
            }
            nextScan=0;
        }

        // While a stroke is painted: show these normals on our copy right away (no card
        // write). False when the mesh has no copy of ours yet; then commit instead.
        internal static bool PreviewNormals(ChaControl character, Renderer renderer, Vector3[] normals)
        {
            var controller=character?character.GetComponent<ClothingUvController>():null;
            Binding binding;
            if(!controller || !renderer || !controller.active.TryGetValue(renderer,out binding) || !binding.Copy || MeshForRenderer(renderer)!=binding.Copy)return false;
            binding.Tangents=SetNormals(binding.Copy,binding.Source,normals,binding.Tangents);
            binding.PreviewUntil=Time.unscaledTime+1f; // By Claude (0.47.3)
            return true;
        }

        private void Release(Renderer renderer,Binding b)
        {
            if(renderer && MeshForRenderer(renderer)==b.Copy)
            {
                Assign(renderer,b.Source);
                if(b.Copy)UnityEngine.Object.Destroy(b.Copy);
            }
            else if(!renderer) { if(b.Copy)UnityEngine.Object.Destroy(b.Copy); }
            else detached.Add(b);
            active.Remove(renderer);
        }

        protected override void OnReload(GameMode mode,bool maintainState)
        {
            base.OnReload(mode,maintainState);
            if (!maintainState) SnapshotLoadedCard();
            Invalidate();
        }

        protected override void OnCoordinateBeingLoaded(ChaFileCoordinate coordinate,bool maintainState)
        {
            base.OnCoordinateBeingLoaded(coordinate,maintainState);
            Invalidate();
        }

        protected override void OnCardBeingSaved(GameMode mode) { }

        private void Invalidate()
        {
            nextScan=0;lastData=lastBodyData=lastFaceData=null;lastOutfit=-1;
            checkedMesh.Clear();checkedKey.Clear();
        }

        private void LateUpdate()
        {
            if(Time.unscaledTime<nextScan || !Started || !ChaControl || ChaControl.nowCoordinate==null ||
                ChaControl.nowCoordinate.clothes==null || ChaControl.objClothes==null)return;
            nextScan=Time.unscaledTime+.55f;
            var data=GetClothesExtData(-1);
            var bodyData=ChaControl.objBody?GetBodyExtData():null;
            var faceData=ChaControl.objHead?GetFaceExtData():null;
            int outfit=ChaControl.fileStatus.coordinateType;
            if(lastData!=data || lastBodyData!=bodyData || lastFaceData!=faceData || outfit!=lastOutfit)
            {checkedMesh.Clear();checkedKey.Clear();lastData=data;lastBodyData=bodyData;lastFaceData=faceData;lastOutfit=outfit;}
            bool bodyEntries=bodyData!=null && bodyData.version==Format && bodyData.data.Count!=0;
            bool faceEntries=faceData!=null && faceData.version==Format && faceData.data.Count!=0;
            if((data==null || data.version!=Format || data.data.Count==0) && !bodyEntries && !faceEntries && active.Count==0 && detached.Count==0)
            { checkedMesh.Clear();checkedKey.Clear();return; }
            ReclaimDetached();
            var seen=new HashSet<Renderer>();
            if(data!=null && data.version==Format)
            {
                for(int slot=0;slot<ChaControl.objClothes.Length;slot++)
                {
                    var root=ChaControl.objClothes[slot];
                    if(!root || !root.transform.IsChildOf(ChaControl.transform))continue;
                    string part=PartKey(ChaControl,slot);
                    if(part==null || !HasEntry(data,part))continue;
                    foreach(var renderer in root.GetComponentsInChildren<Renderer>(true))
                    {
                        string path=RendererKey(ChaControl,root.transform,renderer,part);
                        ScanBinding(renderer,path,data,seen);
                    }
                }
                if(HasEntry(data,AccessoryNormalPrefix))
                    foreach(var item in AccessoryNormalCandidates(ChaControl,null,data))ScanBinding(item.Key,item.Value,data,seen);
                if(HasEntry(data,ClothingPartNormalPrefix))
                    foreach(var item in ClothingNormalCandidates(ChaControl,null,data))ScanBinding(item.Key,item.Value,data,seen);
            }
            foreach(var part in CharacterParts)
            {
                var partData=part==CharacterUvPart.Face?faceData:bodyData;
                if(part==CharacterUvPart.Face?!faceEntries:!bodyEntries)continue;
                foreach(var renderer in PartRoot(ChaControl,part).GetComponentsInChildren<Renderer>(true))
                {
                    if(PartOf(ChaControl,renderer)!=part)continue;
                    string path=PartRendererKey(ChaControl,renderer,part);
                    ScanBinding(renderer,path,partData,seen);
                }
            }
            if(active.Count>0)
            {
                var gone=new List<Renderer>();
                foreach(var item in active)if(!seen.Contains(item.Key))gone.Add(item.Key);
                foreach(var renderer in gone)Release(renderer,active[renderer]);
            }
            if(checkedMesh.Count>seen.Count)
            {
                var gone=new List<Renderer>();
                foreach(var renderer in checkedMesh.Keys)if(!seen.Contains(renderer))gone.Add(renderer);
                foreach(var renderer in gone){checkedMesh.Remove(renderer);checkedKey.Remove(renderer);}
            }
        }

        private void ScanBinding(Renderer renderer,string path,PluginData data,HashSet<Renderer> seen)
        {
            if(!HasEntry(data,path) || !seen.Add(renderer))return;
            Mesh mesh=MeshForRenderer(renderer),last; string oldKey;
            if(!mesh || (checkedMesh.TryGetValue(renderer,out last) && last==mesh &&
                checkedKey.TryGetValue(renderer,out oldKey) && oldKey==path))return;
            Apply(renderer,path,data,false);
            checkedMesh[renderer]=MeshForRenderer(renderer);checkedKey[renderer]=path;
        }

        private void ReclaimDetached()
        {
            // Drop destroyed and retired mesh references. Never destroy the replacement
            // owned by another renderer/plugin when an outfit is removed.
            for(int i=detached.Count-1;i>=0;i--)
            {
                var b=detached[i];
                if(b.Renderer)
                {
                    if(MeshForRenderer(b.Renderer)==b.Copy) { Assign(b.Renderer,b.Source); }
                    else continue;
                }
                if(b.Copy)UnityEngine.Object.Destroy(b.Copy);
                detached.RemoveAt(i);
            }
        }

        private static bool HasEntry(PluginData data,string prefix)
        {
            foreach(var key in data.data.Keys)if(key.StartsWith(prefix,StringComparison.Ordinal))return true;
            return false;
        }

        protected override void OnDestroy()
        {
            foreach(var item in new List<KeyValuePair<Renderer,Binding>>(active))Release(item.Key,item.Value);
            foreach(var b in detached)
            {
                if(b.Renderer && MeshForRenderer(b.Renderer)==b.Copy)Assign(b.Renderer,b.Source);
                if(b.Copy)UnityEngine.Object.Destroy(b.Copy);
            }
            detached.Clear();
            base.OnDestroy();
        }
    }
}
