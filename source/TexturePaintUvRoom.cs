using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class RoomSlot
        {
            internal Renderer Piece;
            internal Material Material;
            internal int Slot;
            internal Mesh Mesh;
            internal int[] Faces;
            internal int[] SelectedFaces;
            internal readonly List<RoomMap> Maps = new List<RoomMap>();
        }

        private sealed class RoomMap
        {
            internal RoomSlot Owner;
            internal int Mode, Width, Height;
            internal Texture Source;
            internal TexturePaintDocument Known;
            internal ClothingColorMaskBinding Mask;
            internal bool Repeat;
        }

        private sealed class RoomImage
        {
            internal readonly List<RoomMap> Owners = new List<RoomMap>();
            internal RoomMap First { get { return Owners[0]; } }
            internal readonly List<int> SelectedFaces = new List<int>();
        }

        private sealed class RoomMesh
        {
            internal int Channel;
            internal Renderer Piece;
            internal Mesh Original;
            internal Vector2[] Before, After;
            internal List<RoomSlot> Slots = new List<RoomSlot>();
        }

        private sealed class UvRoomPlan
        {
            internal TextureProject Project;
            internal Renderer Focus, IslandOwner;
            internal int Slot, Mode, Island, Width, Height;
            internal int[] Selected;
            internal TexturePaintDocument Viewed;
            internal UvIslandRoomLayout.Plan Layout;
            internal readonly List<RoomImage> Images = new List<RoomImage>();
            internal readonly List<RoomMesh> Meshes = new List<RoomMesh>();
        }

        private sealed class RoomStep { internal object Token; internal TexturePaintDocument TokenOwner; internal Vector2[] CopyFromBefore; }
        private UvRoomPlan uvRoomReview;
        private RoomStep uvRoomStepPending;
        private int uvRoomRestoreVertex = -1;
        private Renderer uvRoomRestoreOwner;
        private List<object> uvRoomRestoreRedo;
        private bool uvRoomReviewRequested, uvRoomApplyRequested;
        private string uvRoomNotice;
        private int uvRoomNoticeIsland = -1;
        private static readonly int[] RoomModes = { 0, 1, 2, 3, ClothingMaskMode, 6, 7, HairGlossMode };

        private static bool SameValues<T>(T[] a, T[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            var comparer = EqualityComparer<T>.Default;
            for (int i = 0; i < a.Length; ++i) if (!comparer.Equals(a[i], b[i])) return false;
            return true;
        }

        private void DrawUvIslandRoom(UiTheme theme)
        {
            bool ready = uvPickIsland && uvIsland >= 0 && uvSelected.Count > 0 && !UvSpreadActive &&
                uvMouseId == 0 && !Busy && !gesture && !uvCopyRequested;
            if (uvRoomReview != null && (!ready || uvRoomReview.Focus != target || uvRoomReview.Island != uvIsland))
                uvRoomReview = null;
            bool previous = GUI.enabled;
            GUI.enabled = previous && ready;
            if (GUILayout.Button(new GUIContent("Make room for selected island…", theme.CardPictureIcon, // By Claude (0.50.141): picture icon
                "Find free space for this island. If it needs more room, add only the width needed for the island and its edges. Review the move before applying it."),
                theme.CardImageButton))
            { uvRoomReviewRequested = true; uvRoomNotice = null; }
            GUI.enabled = previous;
            if (!uvPickIsland || uvSelected.Count == 0 || uvIsland != uvRoomNoticeIsland) uvRoomNotice = null;
            if (uvRoomNotice != null) GUILayout.Label(uvRoomNotice, theme.MeshDetail);
        }

        // By Claude (0.50.141): split from DrawUvIslandRoom so the review uses the panel's full width below the cards.
        private void DrawUvIslandRoomReview(UiTheme theme)
        {
            if (uvRoomReview == null) return;
            var p = uvRoomReview;
            GUILayout.BeginVertical(theme.MeshPanel);
            GUILayout.Label(p.Layout.Expands ? "Expand texture canvas" : "Use free space in the existing textures");
            if (p.IslandOwner != p.Focus) GUILayout.Label("Moving island " + (p.Island+1) + " on " + p.IslandOwner.name + ".", theme.MeshDetail);
            GUILayout.Label(p.Width + " × " + p.Height + " → " + p.Layout.Width + " × " + p.Layout.Height +
                " on the displayed texture. " + p.Images.Count + " material texture(s) checked across " + p.Meshes.Count + " mesh(es).", theme.MeshDetail);
            DrawRoomFootprint(p);
            GUILayout.Label("Green marks the new spot. One Undo restores the layout and textures together.", theme.MeshDetail);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent("Apply", "Copy the island's base pixels, paint and masks to the new spot on each affected texture. Each layer stays editable."))) uvRoomApplyRequested = true;
            if (GUILayout.Button("Cancel")) uvRoomReview = null;
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();
        }

        private static void DrawRoomFootprint(UvRoomPlan p)
        {
            var area = GUILayout.GetRect(1f, 76f, GUILayout.ExpandWidth(true));
            if (Event.current.type != EventType.Repaint || area.width <= 0) return;
            float ratio = (float)p.Layout.Width / p.Layout.Height;
            float width = Math.Min(area.width, area.height * ratio), height = width / ratio;
            var canvas = new Rect(area.center.x - width * .5f, area.center.y - height * .5f, width, height);
            Color saved = GUI.color;
            try
            {
                GUI.color = new Color(.10f,.15f,.18f); GUI.DrawTexture(canvas, Texture2D.whiteTexture);
                GUI.color = new Color(.23f,.31f,.42f);
                GUI.DrawTexture(new Rect(canvas.x, canvas.y, width * p.Width / p.Layout.Width, height), Texture2D.whiteTexture);
                var geometry = p.Meshes.Find(item => item.Piece == p.IslandOwner);
                Vector2 min = Vector2.one, max = Vector2.zero;
                foreach (int vertex in p.Selected)
                {
                    Vector2 uv = geometry.After[vertex]; min = Vector2.Min(min,uv); max = Vector2.Max(max,uv);
                }
                var bounds = new Rect(canvas.x + min.x*width, canvas.yMax-max.y*height,
                    Math.Max(2f,(max.x-min.x)*width),Math.Max(2f,(max.y-min.y)*height));
                GUI.color = new Color(.22f,.84f,.57f,.88f); GUI.DrawTexture(bounds,Texture2D.whiteTexture);
            }
            finally { GUI.color = saved; }
        }

        private void TickUvIslandRoom()
        {
            if ((!uvRoomReviewRequested && !uvRoomApplyRequested) || Busy || gesture || HasPendingConfirmation) return;
            bool apply = uvRoomApplyRequested;
            uvRoomReviewRequested = uvRoomApplyRequested = false;
            try
            {
                if (apply)
                {
                    var reviewed = uvRoomReview; uvRoomReview = null;
                    var current = BuildUvRoomPlan();
                    if (!SameRoomPlan(reviewed,current)) throw new InvalidOperationException("The layout or material changed. Review the move again.");
                    ApplyUvIslandRoom(current);
                }
                else ReviewUvIslandRoom();
            }
            catch (Exception ex)
            {
                uvRoomReview = null; uvRoomNotice = ex.Message; uvRoomNoticeIsland = uvIsland;
                Message("Make room for selected island: " + ex.Message);
            }
        }

        private void ReviewUvIslandRoom() { uvRoomReview = BuildUvRoomPlan(); uvRoomNotice = null; }

        private static int RoomGcd(int a, int b) { while (b != 0) { int next = a % b; a = b; b = next; } return a; }

        private UvRoomPlan BuildUvRoomPlan()
        {
            if (!active || !uvEditActive || !UvTargetCurrent() || !ProjectOpen || document == null || !uvPickIsland || uvIsland < 0 ||
                uvMouseId != 0 || UvSpreadActive || multiHistory.IsOpen)
                throw new InvalidOperationException("Select a whole island in the UV editor first.");
            if (MovedUvFaceCount() != 0) throw new InvalidOperationException("Copy or undo the pending UV move first.");
            var item = ProjectOwner(target);
            // By Claude (0.50.162): accessories and hair too. The body and face share skin textures.
            var targetPart = ClothingUvController.PartOf(character,target);
            if (uvEditChannel != 0 || uvChannel != 0 || item == null || !item.Root || item.Slot < 0 ||
                targetPart == CharacterUvPart.Body || targetPart == CharacterUvPart.Face)
                throw new InvalidOperationException("Choose a garment, accessory or hair and its primary UVs to make room automatically.");
            int[] selected = uvIslands.Vertices[uvIsland];
            if (selected.Length == 0 || !uvSelected.SetEquals(selected))
                throw new InvalidOperationException("Select one entire island in Islands mode.");
            // The editor concatenates vertex arrays from the visible renderers. Material
            // triangles and the mesh UV controller always use renderer-local indices.
            var part = uvParts.Find(piece => selected[0] >= piece.Offset && selected[0] < piece.Offset+piece.Count);
            if (part == null || !part.Renderer || Array.Exists(selected, v => v < part.Offset || v >= part.Offset+part.Count))
                throw new InvalidOperationException("The island's mesh changed. Reopen the UV editor and select the island again.");
            var plan = new UvRoomPlan { Project=activeProject, Focus=target, IslandOwner=part.Renderer, Slot=slot, Mode=mode, Island=uvIsland,
                Selected=Array.ConvertAll(selected, vertex => vertex-part.Offset), Viewed=document, Width=document.Width, Height=document.Height };
            var owners = ConnectedRoomSlots(plan.IslandOwner);
            var occupied=new List<UvIslandRoomLayout.Surface>();
            var chosen=new HashSet<int>(plan.Selected);
            var selectedTriangles=new List<int>();
            var constants=new Dictionary<Texture,bool>();
            foreach (var owner in owners)
            {
                string problem;
                if (!ClothingUvController.CanEdit(character,owner.Piece,out problem)) throw new InvalidOperationException(problem);
                var ownerPart=ClothingUvController.PartOf(character,owner.Piece); // By Claude (0.50.162)
                if(ownerPart==CharacterUvPart.Body || ownerPart==CharacterUvPart.Face)
                    throw new InvalidOperationException("A body or face shares one of these working textures and needs its own UV mapping.");
                CheckExtraRoomMaps(owner,constants);
                if (owner.Faces==null) throw new InvalidOperationException("A material sharing this layout uses an unsupported submesh.");
                if (owner.Mesh.subMeshCount>owner.Piece.sharedMaterials.Length)
                    throw new InvalidOperationException("A mesh sharing this layout has submeshes without material assignments.");
                var mesh=plan.Meshes.Find(m=>m.Piece==owner.Piece);
                if (mesh==null)
                {
                    mesh=new RoomMesh { Piece=owner.Piece, Original=ClothingUvController.OriginalMeshFor(character,owner.Piece), Before=owner.Mesh.uv };
                    if (mesh.Before.Length!=owner.Mesh.vertexCount) throw new InvalidOperationException(owner.Piece.name+" has no complete primary UV set.");
                    mesh.After=(Vector2[])mesh.Before.Clone();
                    plan.Meshes.Add(mesh);
                }
                bool newFaces=!mesh.Slots.Exists(previous=>previous.Faces==owner.Faces);
                mesh.Slots.Add(owner);
                var local=new List<int>();
                if (owner.Piece==plan.IslandOwner)
                    for (int f=0;f<owner.Faces.Length;f+=3)
                    {
                        int a=owner.Faces[f],b=owner.Faces[f+1],c=owner.Faces[f+2];
                        int count=(chosen.Contains(a)?1:0)+(chosen.Contains(b)?1:0)+(chosen.Contains(c)?1:0);
                        if (count!=0 && count!=3) throw new InvalidOperationException("The island shares vertices with neighbouring faces. Use a separate island.");
                        if(count==3) {local.Add(a);local.Add(b);local.Add(c);}
                    }
                if(newFaces) selectedTriangles.AddRange(local);
                owner.SelectedFaces=local.ToArray();
                foreach (var map in owner.Maps)
                {
                    var image=plan.Images.Find(i=>RoomMapsShare(i.First,map));
                    if(image==null){ image=new RoomImage(); plan.Images.Add(image); }
                    foreach(var other in image.Owners)
                        if(other.Width!=map.Width || other.Height!=map.Height || other.Repeat!=map.Repeat || other.Source!=map.Source ||
                            (map.Known!=null && other.Known!=null && other.Known!=map.Known))
                            throw new InvalidOperationException("Two slots have conflicting edits or sampling settings for the same material texture.");
                    if(!image.Owners.Exists(previous=>previous.Owner.Faces==owner.Faces)) image.SelectedFaces.AddRange(local);
                    image.Owners.Add(map);
                }
            }
            // Some garments assign a 2 × 2 solid fallback normal or mask. Its
            // value is identical at every UV and it has no user pixels to move.
            plan.Images.RemoveAll(image=>image.Owners.TrueForAll(map=>map.Known==null) &&
                Math.Min(image.First.Width,image.First.Height)<16 && image.First.Source &&
                UniformRoomTexture(image.First.Source,constants));
            if(selectedTriangles.Count==0 || plan.Images.Count==0)throw new InvalidOperationException("The selected island has no paintable material faces.");
            int gw=plan.Width,gh=plan.Height,largestWidth=plan.Width;
            foreach(var image in plan.Images)
            {
                foreach(var map in image.Owners)
                    CheckRoomMapping(map);
                gw=RoomGcd(gw,image.First.Width); gh=RoomGcd(gh,image.First.Height);
                largestWidth=Math.Max(largestWidth,image.First.Width);
            }
            string reason;
            var focus=plan.Meshes.Find(m=>m.Piece==plan.IslandOwner);
            bool canWiden=true;
            var tileCoordinates=PrepareRoomTileCoordinates(plan,occupied,ref canWiden);
            // Advance by whole pixels on every map, up to the first map that reaches 4096.
            int maxWidth=canWiden ? (4096 / (largestWidth / gw)) * (plan.Width / gw) : plan.Width;
            int minGrowthCells=1;
            foreach(var image in plan.Images)
            {
                var map=image.First;
                if(!map.Repeat) continue;
                var existing=image.Owners.Find(owner => owner.Known!=null);
                int sourceWidth=existing==null ? map.Width : existing.Known.AtlasBaseWidth;
                // The two ends of a repeated texture sample opposite edges of the
                // original. Give the new far-edge border its own pixels on each move.
                int border=UvTextureCopy.Padding;
                int required=Math.Max(border,2*border-(map.Width-sourceWidth));
                int texelsPerCell=map.Width/gw;
                minGrowthCells=Math.Max(minGrowthCells,(required+texelsPerCell-1)/texelsPerCell);
            }
            int minAddedWidth=minGrowthCells*(plan.Width/gw);
            if(!UvIslandRoomLayout.TryPlan(plan.Width,plan.Height,gw,gh,tileCoordinates[focus],selectedTriangles.ToArray(),occupied,maxWidth,minAddedWidth,out plan.Layout,out reason))
                throw new InvalidOperationException(reason);
            foreach(var mesh in plan.Meshes)
                foreach(var owner in mesh.Slots)
                    foreach(int vertex in owner.Faces)
                    {
                        bool moves=mesh.Piece==plan.IslandOwner && chosen.Contains(vertex);
                        if(!moves && !plan.Layout.Expands) continue;
                        Vector2 mapped=plan.Layout.Map(tileCoordinates[mesh][vertex],moves);
                        // Widening never changes the vertical repeat of stationary islands.
                        if(!moves) mapped.y=mesh.Before[vertex].y;
                        mesh.After[vertex]=mapped;
                    }
            foreach(var image in plan.Images)
                foreach(var map in image.Owners)
                {
                    if(map.Mask==null) continue;
                    var mesh=plan.Meshes.Find(m=>m.Piece==map.Owner.Piece);
                    // Widening preserves stationary texels in the original horizontal
                    // range and leaves their vertical UVs alone. With identity mappings
                    // a stationary island beyond the top/bottom is still sampling them.
                    bool checkWholeSlot=plan.Layout.Expands &&
                        (map.Owner.Material.GetTextureScale("_MainTex")!=Vector2.one ||
                         map.Owner.Material.GetTextureOffset("_MainTex")!=Vector2.zero ||
                         map.Mask.Scale!=Vector2.one || map.Mask.Offset!=Vector2.zero ||
                         Array.Exists(map.Owner.Faces,v=>mesh.Before[v].x<0f || mesh.Before[v].x>1f));
                    int[] affected=checkWholeSlot ? map.Owner.Faces : map.Owner.SelectedFaces;
                    map.Mask.CheckUvMove(map.Owner.Material,mesh.Before,mesh.After,affected);
                }
            return plan;
        }

        private List<RoomSlot> ConnectedRoomSlots(Renderer islandOwner)
        {
            var slots = new List<RoomSlot>();
            var roots=new HashSet<Transform>{ProjectOwner(target).Root};
            // Nested garment pieces can share one Maker mask. Existing project
            // aliases may also point at an owner outside the focused garment.
            foreach(var saved in namedTextures.Values) AddRoomOwner(roots,saved.Edit.Renderer);
            foreach(var opened in documents.Values) AddRoomOwner(roots,opened.Renderer);
            foreach(var alias in multiAliases.Values) AddRoomOwner(roots,alias.Entry.Renderer);
            foreach(var paused in uvGroupSlots) AddRoomOwner(roots,paused.Renderer);
            AddRoomOwner(roots,target);
            AddRoomOwner(roots,islandOwner);
            var visited=new HashSet<Renderer>();
            foreach(var root in roots)
            foreach (var piece in root.GetComponentsInChildren<Renderer>(true))
            {
                if (!piece || !visited.Add(piece) || !OwnsPaintTransform(piece.transform)) continue;
                var mesh = ClothingUvController.MeshForRenderer(piece);
                if (!mesh) continue;
                int materialCount = piece.sharedMaterials.Length;
                int previousSubmesh=-1;
                int[] previousFaces=null;
                for (int index=0; index<materialCount; index++)
                {
                    var material=MultiOriginalMaterial(piece,index);
                    if (!material) continue;
                    var member=new RoomSlot { Piece=piece, Slot=index, Mesh=mesh, Material=material };
                    // Additional passes share the UV geometry but each owns its material maps.
                    int sub=PaintingMeshIdentity.SubmeshForMaterial(mesh,index);
                    if (sub!=previousSubmesh)
                    {
                        previousSubmesh=sub;
                        previousFaces=sub>=0 && mesh.isReadable && mesh.GetTopology(sub)==MeshTopology.Triangles ? mesh.GetTriangles(sub) : null;
                    }
                    member.Faces=previousFaces;
                    DescribeRoomMaps(member);
                    slots.Add(member);
                }
            }
            var first=slots.Find(s=>s.Piece==target && s.Slot==slot);
            if (first==null) throw new InvalidOperationException("The selected material is no longer on this garment.");
            var owners=new List<RoomSlot>{first};
            var seen=new HashSet<RoomSlot>{first};
            // A shared image or a shared vertex ties a slot to this layout, even if its
            // checkbox is off. Follow those ties until all affected slots are represented.
            for (int at=0;at<owners.Count;at++)
                foreach (var candidate in slots)
                    if (!seen.Contains(candidate) && RoomSlotsConnected(owners[at],candidate)) { seen.Add(candidate); owners.Add(candidate); }
            return owners;
        }

        private void AddRoomOwner(HashSet<Transform> roots,Renderer piece)
        {
            if(!piece || !OwnsPaintTransform(piece.transform))return;
            if(character.objClothes!=null)
                foreach(var garment in character.objClothes)
                    if(garment && piece.transform.IsChildOf(garment.transform)){roots.Add(garment.transform);return;}
            // By Claude (0.50.162): an accessory or hairstyle brings all of its own meshes, like a
            // garment. An independently opened body can only be connected by a real shared
            // working document. Look at its renderer, not the whole rig.
            var owner=ProjectOwner(piece);
            if(owner!=null && owner.Root && piece.transform.IsChildOf(owner.Root) &&
                (owner.Accessory || ClothingUvController.PartOf(character,piece)==CharacterUvPart.Hair)){roots.Add(owner.Root);return;}
            roots.Add(piece.transform);
        }

        private static readonly string[] AdditionalRoomProperties = {
            "_BumpMap","_ParallaxMap","_OcclusionMap","_EmissionMap","_MetallicGlossMap","_SpecGlossMap",
            "_DetailAlbedoMap","_DetailNormalMap","_BaseMap","_MetallicMap","_RoughnessMap","_EmissionMask"
        };

        private void CheckExtraRoomMaps(RoomSlot owner,Dictionary<Texture,bool> constants)
        {
            var material=owner.Material;
            foreach(string property in AdditionalRoomProperties)
            {
                if (owner.Maps.Exists(m => Properties[m.Mode] == property)) continue;
                Texture image=AssignedPaintTexture(material,property);
                if(!image || (image.width==1 && image.height==1))continue;
                if(material.shader && (material.shader.name=="Standard" || material.shader.name=="Standard (Specular setup)"))
                {
                    if(property=="_EmissionMap" && !material.IsKeywordEnabled("_EMISSION") ||
                        property=="_BumpMap" && !material.IsKeywordEnabled("_NORMALMAP") ||
                        property=="_ParallaxMap" && !material.IsKeywordEnabled("_PARALLAXMAP") ||
                        property=="_SpecGlossMap" && !material.IsKeywordEnabled("_SPECGLOSSMAP") ||
                        property=="_MetallicGlossMap" && !material.IsKeywordEnabled("_METALLICGLOSSMAP") ||
                        (property=="_DetailAlbedoMap" || property=="_DetailNormalMap") && !material.IsKeywordEnabled("_DETAIL_MULX2") ||
                        property=="_OcclusionMap" && material.HasProperty("_OcclusionStrength") && material.GetFloat("_OcclusionStrength")==0f)
                        continue;
                }
                if((property=="_DetailAlbedoMap" || property=="_DetailNormalMap") &&
                    material.HasProperty("_UVSec") && material.GetFloat("_UVSec")==1f)continue;
                if(material.GetTextureScale(property).Equals(Vector2.zero))continue;
                if(!UniformRoomTexture(image,constants))throw new InvalidOperationException(owner.Piece.name+" also uses "+property+". This texture has visible detail and cannot move with the island.");
            }
        }

        private bool UniformRoomTexture(Texture image,Dictionary<Texture,bool> constants)
        {
            bool uniform;
            if(constants.TryGetValue(image,out uniform))return uniform;
            if(!(image is Texture2D || image is RenderTexture) || image.width>4096 || image.height>4096)return false;
            EnsureWorkspaceGrowth((long)image.width*image.height*12);
            byte[] rgba=ReadPaintPixels(image);
            uniform=true;
            for(int i=4;i<rgba.Length;i++)if(rgba[i]!=rgba[i%4]){uniform=false;break;}
            constants.Add(image,uniform);return uniform;
        }

        private void DescribeRoomMaps(RoomSlot owner)
        {
            foreach(int m in UvMapModes(owner.Material, owner.Piece, owner.Slot))
            {
                string property=Properties[m];
                if(UvMapChannel(owner.Material,m,0)!=0) continue;
                ClothingColorMaskBinding mask = null;
                Texture source;
                if(m==ClothingMaskMode)
                {
                    mask=MultiMaskBinding(owner.Piece,owner.Slot,owner.Material);
                    if(mask==null || !mask.CanEdit) continue;
                    source=mask.Mask;
                }
                else
                {
                    if(!owner.Material.HasProperty(property) && m < FirstCustomTextureMode)continue;
                    source=AssignedPaintTexture(owner.Material,property);
                }
                string key=mask!=null?MaskDocumentKey(mask):MultiDocumentKey(owner.Piece,owner.Slot,property);
                var entry=ExistingMultiEntry(key,source);
                var known=entry==null?null:entry.Document;
                foreach(var saved in namedTextures.Values)
                    if(saved.Edit.Renderer==owner.Piece && saved.Edit.Slot==owner.Slot && saved.Info.Property==property)
                    {
                        if(known!=null && known!=saved.Edit.Document)
                            throw new InvalidOperationException("The project has conflicting working edits for "+owner.Piece.name+".");
                        known=saved.Edit.Document;break;
                    }
                if (!source && known==null) continue;
                int w=known!=null?known.Width:source.width,h=known!=null?known.Height:source.height;
                owner.Maps.Add(new RoomMap { Owner=owner,Mode=m,Source=source,Known=known,Mask=mask,Width=w,Height=h,
                    Repeat=!source || source.wrapMode==TextureWrapMode.Repeat });
            }
        }

        private void CheckRoomMapping(RoomMap map)
        {
            if (map.Mode >= FirstCustomTextureMode) CheckUvCustomMap(map.Owner.Material, map.Owner.Piece, map.Owner.Slot, map.Mode);
            Vector2 scale,offset;
            if(map.Mask!=null)map.Mask.MeshToMask(map.Owner.Material,out scale,out offset);
            else {scale=map.Owner.Material.GetTextureScale(Properties[map.Mode]);offset=map.Owner.Material.GetTextureOffset(Properties[map.Mode]);}
            if(!scale.Equals(Vector2.one) || !offset.Equals(Vector2.zero))
                throw new InvalidOperationException(Modes[map.Mode]+" on "+map.Owner.Piece.name+" uses texture tiling or an offset. Its layout cannot be moved automatically.");
            if(map.Width<1 || map.Height<1 || map.Width>4096 || map.Height>4096)throw new InvalidOperationException("One of the garment textures exceeds the painting size limit.");
        }

        private bool RoomMapsShare(RoomMap a,RoomMap b)
        {
            if(a.Mode!=b.Mode)return false;
            if(a.Known!=null && a.Known==b.Known)return true;
            if(a.Mask!=null && b.Mask!=null)return SameMultiMaskOwner(a.Mask,a.Owner.Piece,a.Owner.Material,b.Mask,b.Owner.Piece,b.Owner.Material);
            return a.Source==b.Source && SameMaterialDestination(a.Owner.Piece,a.Owner.Material,b.Owner.Piece,b.Owner.Material);
        }

        private bool RoomSlotsConnected(RoomSlot a,RoomSlot b)
        {
            if(a.Piece==b.Piece && a.Faces!=null && b.Faces!=null && new HashSet<int>(a.Faces).Overlaps(b.Faces))return true;
            foreach(var first in a.Maps) foreach(var second in b.Maps) if(RoomMapsShare(first,second))return true;
            return false;
        }

        private bool SameRoomPlan(UvRoomPlan a,UvRoomPlan b)
        {
            if(a==null || a.Project!=b.Project || a.Focus!=b.Focus || a.IslandOwner!=b.IslandOwner || a.Slot!=b.Slot || a.Mode!=b.Mode || a.Viewed!=b.Viewed ||
                a.Island!=b.Island || !SameValues(a.Selected,b.Selected) || a.Layout.Width!=b.Layout.Width || a.Layout.Height!=b.Layout.Height ||
                !a.Layout.Shift.Equals(b.Layout.Shift) || a.Images.Count!=b.Images.Count || a.Meshes.Count!=b.Meshes.Count)return false;
            for(int i=0;i<a.Meshes.Count;i++)
                if(a.Meshes[i].Piece!=b.Meshes[i].Piece || a.Meshes[i].Original!=b.Meshes[i].Original ||
                    !SameValues(a.Meshes[i].Before,b.Meshes[i].Before) || !SameValues(a.Meshes[i].After,b.Meshes[i].After))return false;
            for(int i=0;i<a.Images.Count;i++)
            {
                var old=a.Images[i].Owners; var next=b.Images[i].Owners;
                if(old.Count!=next.Count)return false;
                for(int j=0;j<old.Count;j++)
                    if(old[j].Owner.Piece!=next[j].Owner.Piece || old[j].Owner.Slot!=next[j].Owner.Slot ||
                        old[j].Owner.Material!=next[j].Owner.Material || old[j].Source!=next[j].Source || old[j].Known!=next[j].Known ||
                        old[j].Width!=next[j].Width || old[j].Height!=next[j].Height || old[j].Mode!=next[j].Mode || old[j].Repeat!=next[j].Repeat ||
                        !SameValues(old[j].Owner.Faces,next[j].Owner.Faces))return false;
            }
            return true;
        }
    }
}
