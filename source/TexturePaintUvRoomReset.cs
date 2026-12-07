using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintDocument
    {
        internal sealed class RoomBackup
        {
            internal Guid Group;
            internal int Members;
            internal byte[] Data;
            internal bool Legacy;
            internal HashSet<Guid> Peers=new HashSet<Guid>();
            internal HashSet<string> Layouts=new HashSet<string>(StringComparer.Ordinal);
            internal void Write(BinaryWriter writer)
            {
                writer.Write(Group.ToByteArray()); writer.Write(Members);
                writer.Write(Data.Length); writer.Write(Data);
                writer.Write(Legacy);
                writer.Write(Peers.Count); foreach(var peer in Peers) writer.Write(peer.ToByteArray());
                writer.Write(Layouts.Count); foreach(var layout in Layouts) writer.Write(layout);
            }
            internal static RoomBackup Read(BinaryReader reader, Action<long> reserve, long used,int version)
            {
                var group = new Guid(ReadExact(reader, 16));
                int members = reader.ReadInt32(), bytes = reader.ReadInt32();
                if (group == Guid.Empty || members < 1 || bytes < 1 || bytes > 3 * MaxEditableBytes)
                    throw new IOException("Invalid pre-expansion texture backup.");
                if (reserve != null) reserve(used + bytes);
                var backup=new RoomBackup { Group=group, Members=members, Data=ReadExact(reader,bytes), Legacy=version==13 };
                if(version>=14)
                {
                    backup.Legacy=reader.ReadBoolean();
                    int peers=reader.ReadInt32();
                    if(peers<0 || peers>65536) throw new IOException("Invalid UV reset texture list.");
                    for(int i=0;i<peers;i++) backup.Peers.Add(new Guid(ReadExact(reader,16)));
                    int layouts=reader.ReadInt32();
                    if(layouts<0 || layouts>65536) throw new IOException("Invalid UV reset mesh list.");
                    for(int i=0;i<layouts;i++) backup.Layouts.Add(ReadBoundedString(reader,16384));
                }
                return backup;
            }
        }

        private RoomBackup roomBackup;
        internal RoomBackup UvBackup { get { return roomBackup; } }
        internal Guid RoomResetGroup { get { return roomBackup == null ? Guid.Empty : roomBackup.Group; } }
        internal int RoomResetMembers { get { return roomBackup == null ? 0 : roomBackup.Members; } }

        internal sealed class UvResetBatch
        {
            private readonly List<RoomBackup> prepared=new List<RoomBackup>();
            internal readonly HashSet<string> Layouts=new HashSet<string>(StringComparer.Ordinal);

            internal RoomBackup Prepare(TexturePaintDocument doc)
            {
                var old=doc.roomBackup;
                var next=old==null ? doc.CaptureRoomBackup() : new RoomBackup {
                    Group=old.Group, Members=old.Members, Legacy=old.Legacy, Data=old.Data,
                    Peers=new HashSet<Guid>(old.Peers), Layouts=new HashSet<string>(old.Layouts,StringComparer.Ordinal) };
                next.Layouts.UnionWith(Layouts);
                prepared.Add(next);
                return next;
            }

            // A later copy can include a newly opened map or share a texture with
            // a different mesh. Keep the original pixels and link the actual participants.
            internal void Finish()
            {
                foreach(var backup in prepared)
                    foreach(var other in prepared)
                        if(backup.Group!=other.Group) backup.Peers.Add(other.Group);
            }
        }

        private RoomBackup CaptureRoomBackup()
        {
            using (var buffer = new MemoryStream())
            {
                using (var zip = new GZipStream(buffer, CompressionMode.Compress, true))
                using (var writer = new BinaryWriter(zip))
                {
                    WriteRoomImage(writer);
                    writer.Write(Companion != null);
                    if (Companion != null) Companion.WriteRoomImage(writer);
                }
                return new RoomBackup { Group=Guid.NewGuid(), Members=1, Data=buffer.ToArray() };
            }
        }

        private void WriteRoomImage(BinaryWriter writer)
        {
            writer.Write(Identity ?? "");
            WriteDocument(writer, 12);
            WriteLayerOrigins(writer);
            foreach(var layer in Layers) { writer.Write(layer.LinkGroupId ?? ""); writer.Write(layer.LinkGroupNumber); }
            writer.Write(ColorSelectionMask != null);
            if (ColorSelectionMask != null) writer.Write(ColorSelectionMask);
        }

        private ResolutionState RoomResolution()
        {
            return new ResolutionState { Width=Width, Height=Height, Original=Original, Selection=ColorSelectionMask,
                UvBaseCoverage=UvBaseCoverage, AtlasX=atlasX, AtlasY=atlasY, AtlasRepeats=atlasRepeats,
                SeparatedSkinBase=HasSeparatedSkinBase };
        }

        private Change ReadRoomImage(BinaryReader reader, Action<long> check, ref long reserved)
        {
            string identity = ReadBoundedString(reader, 4096);
            long prior = reserved, pixels = 0, paint = 0;
            var saved = ReadDocument(reader, identity, Property,
                delegate(int w,int h) { pixels=(long)w*h*10; check(prior+pixels); },
                bytes => check(prior+pixels+bytes), ref paint, 12);
            saved.ReadLayerOrigins(reader);
            foreach(var layer in saved.Layers) { string id=ReadBoundedString(reader,4096); layer.LinkGroupId=id.Length==0?null:id; layer.LinkGroupNumber=reader.ReadInt32(); }
            var change = AtlasStackChange("Reset UVs and restore textures");
            change.NewLayers=saved.Layers; change.NewActive=saved.ActiveLayer;
            change.OldResolution=RoomResolution(); change.NewResolution=saved.RoomResolution();
            if (reader.ReadBoolean()) change.NewResolution.Selection=ReadExact(reader,saved.Width*saved.Height);
            change.Bytes=Original.LongLength+saved.Original.LongLength+LayerBytes(change.OldLayers)+LayerBytes(change.NewLayers);
            reserved += pixels+LayerBytes(change.NewLayers);
            return change;
        }

        internal Action PrepareRoomReset(Action<long> check, out long cost)
        {
            if (roomBackup==null || InStroke || HasPendingOpacity ||
                (Companion!=null && (Companion.InStroke || Companion.HasPendingOpacity)))
                throw new InvalidOperationException("The saved UV texture is unavailable or still being edited.");
            cost=0;
            Change change;
            using (var zip=new GZipStream(new MemoryStream(roomBackup.Data,false),CompressionMode.Decompress))
            using (var reader=new BinaryReader(zip))
            {
                change=ReadRoomImage(reader,check,ref cost);
                bool hadCompanion=reader.ReadBoolean();
                if (hadCompanion && Companion==null)
                    throw new InvalidOperationException("The linked texture has changed since the UV edit. Restore its link before resetting.");
                if (hadCompanion) change.Linked=Companion.ReadRoomImage(reader,check,ref cost);
                else if (Companion!=null) { change.RemovedCompanion=Companion; change.Bytes+=Companion.EstimatedBytes; }
            }
            change.OldResolution.ChangeRoomBackup=change.NewResolution.ChangeRoomBackup=true;
            change.OldResolution.Backup=roomBackup;
            change.Bytes+=roomBackup.Data.LongLength;
            check(cost);
            var install=PrepareResizeInstallation(change);
            var node=new LinkedListNode<Change>(change);
            return delegate { install(); Push(change,node); };
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private string ResetLayoutKey(Renderer piece,int channel) { return channel+"|"+ProjectPath(PaintRoot,piece); }

        private string ResetPartKey(UvEditPart part)
        {
            return part.ResetKey ?? (part.ResetKey=ResetLayoutKey(part.Renderer,uvEditChannel));
        }

        private bool MatchesResetLayout(DocumentEntry entry)
        {
            var backup=entry==null || entry.Document==null ? null : entry.Document.UvBackup;
            if(backup==null) return false;
            foreach(var part in uvParts)
                if((backup.Legacy && uvEditChannel==0 && entry.Renderer==part.Renderer) || backup.Layouts.Contains(ResetPartKey(part))) return true;
            return false;
        }

        private bool HasUvResetBackup()
        {
            foreach(var entry in documents.Values) if(MatchesResetLayout(entry)) return true;
            foreach(var record in namedTextures.Values) if(MatchesResetLayout(record.Edit)) return true;
            return false;
        }

        private void ResetRoomTextures()
        {
            if (Busy || gesture || multiHistory.IsOpen || !UvTargetCurrent() || !CanEditTarget || document==null)
                throw new InvalidOperationException("Finish the current edit before resetting.");
            var entries=new HashSet<DocumentEntry>(documents.Values);
            foreach(var record in namedTextures.Values) if(record.Edit!=null) entries.Add(record.Edit);
            var available=new HashSet<TexturePaintDocument>();
            var groups=new HashSet<Guid>();
            var layouts=new HashSet<string>(StringComparer.Ordinal);
            foreach(var part in uvParts) layouts.Add(ResetPartKey(part));
            foreach(var entry in entries)
            {
                if(entry==null || entry.Document==null || entry.Document.UvBackup==null) continue;
                available.Add(entry.Document);
                if(MatchesResetLayout(entry)) groups.Add(entry.Document.RoomResetGroup);
            }
            var docs=new List<TexturePaintDocument>();
            bool added;
            do
            {
                added=false;
                foreach(var doc in available)
                {
                    var backup=doc.UvBackup;
                    if(docs.Contains(doc) || !(groups.Contains(backup.Group) || backup.Layouts.Overlaps(layouts))) continue;
                    docs.Add(doc); groups.Add(backup.Group); groups.UnionWith(backup.Peers);
                    layouts.UnionWith(backup.Layouts); added=true;
                }
            } while(added);
            if(docs.Count==0) throw new InvalidOperationException("No saved texture state was found for these UVs.");
            foreach(var id in groups)
            {
                var member=docs.Find(d=>d.RoomResetGroup==id);
                if(member==null || docs.FindAll(d=>d.RoomResetGroup==id).Count!=member.RoomResetMembers)
                    throw new InvalidOperationException("Open all the textures affected by the UV move before resetting. The UVs and textures are still intact.");
            }
            // Version 13 saved expansion groups without renderer paths.
            if(docs.Exists(d=>d.UvBackup.Legacy))
                foreach(var owner in ConnectedRoomSlots(target)) layouts.Add(ResetLayoutKey(owner.Piece,0));
            var geometry=new RoomGeometryHistory { Character=character, Project=activeProject };
            var controller=character.GetComponent<ClothingUvController>();
            foreach(var piece in PaintRoot.GetComponentsInChildren<Renderer>(true))
            {
                string path=ProjectPath(PaintRoot,piece);
                for(int channel=0;channel<=1;channel++)
                {
                    if(!layouts.Remove(channel+"|"+path)) continue;
                    var mesh=ClothingUvController.MeshForRenderer(piece);
                    if(!mesh || !mesh.isReadable) throw new InvalidOperationException("The affected mesh is unavailable.");
                    var before=channel==0 ? mesh.uv : mesh.uv2;
                    var after=controller.LoadedLayout(piece,channel);
                    if(after.Length!=before.Length) throw new InvalidOperationException("The mesh no longer matches the loaded UV layout.");
                    if(!SameValues(before,after)) geometry.Meshes.Add(new RoomMesh { Piece=piece, Channel=channel,
                        Original=ClothingUvController.OriginalMeshFor(character,piece), Before=before, After=after });
                }
            }
            if(layouts.Count!=0) throw new InvalidOperationException("Restore the affected meshes on this outfit before resetting their UVs.");
            var installs=new List<Action>();
            var oldTokens=new List<object>(); var newTokens=new List<object>();
            long reserved=0;
            foreach (var doc in docs)
            {
                long cost;
                installs.Add(doc.PrepareRoomReset(bytes=>EnsureWorkspaceGrowth(reserved+bytes),out cost));
                reserved+=cost; oldTokens.Add(doc.UndoToken);
            }
            CommitRoomGeometry(geometry,true);
            try
            {
                for (int i=0;i<docs.Count;i++) { installs[i](); newTokens.Add(docs[i].UndoToken); }
                multiHistory.RecordFinishedGroup(docs,oldTokens,newTokens,document,
                    forward=>RoomGeometryReady(geometry,forward),forward=>CommitRoomGeometry(geometry,forward),RefreshRoomGeometry);
            }
            catch
            {
                for(int i=docs.Count-1;i>=0;i--) if(docs[i].UndoToken!=oldTokens[i])docs[i].Undo();
                CommitRoomGeometry(geometry,false); RefreshRoomGeometry(); throw;
            }
            uvUndo.Add(new RoomStep { Token=docs[0].UndoToken, TokenOwner=docs[0], CopyFromBefore=uvCopyFrom }); uvRedo.Clear();
            RefreshResizedPreviews(); RefreshRoomGeometry();
            Message("Reset UVs and restored "+docs.Count+" texture(s). Undo UV brings back the previous layout, texture pixels and later paint.");
        }
    }
}
