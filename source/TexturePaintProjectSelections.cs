using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private const int SlotFileMagic = 0x534C5343, MaxSelectionSlots = 4096, MaxSlotBindings = 8192;
        private const long MaxSelectionFileBytes = 256L * 1024 * 1024;
        private static readonly Encoding SlotUtf8 = new UTF8Encoding(false, true);
        private bool selectionSlotsDirty;

        private SlotTarget SelectionSlotTarget(TexturePaintDocument doc, TexturePaintSurface mesh, Renderer renderer, int index, Material original)
        {
            var result = new SlotTarget { Document = doc, Surface = mesh, Renderer = renderer, Material = index, Original = original };
            foreach (var record in namedTextures.Values)
            {
                if (record.Edit.Document != doc || record.Edit.Renderer != renderer || record.Edit.Slot != index) continue;
                var info = record.Info;
                result.TextureKey = info.Key;
                if (record.SelectionBindingKey == null)
                    record.SelectionBindingKey = SelectionBindingKeyOf(info);
                result.TargetKey = record.SelectionBindingKey;
                break;
            }
            return result;
        }

        private static string SelectionBindingKeyOf(TextureProjectEntry info) // By Claude (0.50.285): also for paths
        {
            return ProjectKey(info.ItemKey, info.CharacterKey, info.ItemSlot.ToString(CultureInfo.InvariantCulture),
                info.MeshPath, info.Slot.ToString(CultureInfo.InvariantCulture), info.Material, info.Geometry);
        }

        private void ClearSelectionSlots()
        {
            selectionSlots.Clear();
            selectionSlotsDirty = pendingSlotSave = false;
            selectionSlotName = "";
            selectionSlotCount = 0;
            pendingSlotDelete = null;
            chosenSlot = lastSlotClick = -1;
            pendingChosenSlot = -2;
        }

        private long SavedSelectionBytes()
        {
            long total = 0;
            foreach (var slot in selectionSlots) total += slot.Bytes;
            return total;
        }

        private void CheckSelectionSlotCapacity(SelectionSlot next)
        {
            if (selectionSlots.Count >= MaxSelectionSlots || SavedSelectionBytes() + next.Bytes > MaxSelectionFileBytes)
                throw new InvalidOperationException("These saved selections are too large. Remove an unused selection and try again.");
            EnsureWorkspaceGrowth(next.Bytes);
        }

        private void WriteProjectSelections(Stream output)
        {
            var writer = new BinaryWriter(output);
            writer.Write(SlotFileMagic);
            writer.Write(1);
            writer.Write(selectionSlots.Count);
            foreach (var slot in selectionSlots)
            {
                WriteSlotText(writer, slot.Name);
                writer.Write(slot.Areas.Count);
                var faceIds = new Dictionary<SlotBinding, int[]>();
                foreach (var entry in slot.Faces) faceIds.Add(entry.Binding, entry.Faces);
                foreach (var area in slot.Areas)
                {
                    writer.Write(area.Width); writer.Write(area.Height); writer.Write(area.Count);
                    writer.Write(area.ByBrush); writer.Write(area.ByColor);
                    writer.Write(area.TextureKeys.Count);
                    foreach (string key in area.TextureKeys) WriteSlotText(writer, key);
                    writer.Write(area.Packed == null ? 0 : area.Packed.Length);
                    if (area.Packed != null) writer.Write(area.Packed);
                    writer.Write(area.Bindings.Count);
                    foreach (var binding in area.Bindings)
                    {
                        WriteSlotText(writer, binding.TargetKey);
                        binding.Mapping.WriteTo(writer);
                        WriteSlotInts(writer, faceIds[binding]);
                    }
                    if (output.Position > MaxSelectionFileBytes) throw new IOException("The project's saved selections are too large.");
                }
            }
            writer.Flush();
        }

        private List<SelectionSlot> ReadProjectSelections(TextureProject project)
        {
            if (project.SelectionPayload == Guid.Empty) return new List<SelectionSlot>();
            using (var file = new FileStream(TextureProjectStore.SelectionPath(project.Folder, project.SelectionPayload),
                FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                if (file.Length > MaxSelectionFileBytes) throw new IOException("The project's saved selections are too large.");
                EnsureWorkspaceGrowth(file.Length);
                return ReadSelectionSlots(file);
            }
        }

        private static List<SelectionSlot> ReadSelectionSlots(Stream input)
        {
            var reader = new BinaryReader(input);
            if (input.Length > MaxSelectionFileBytes || reader.ReadInt32() != SlotFileMagic || reader.ReadInt32() != 1)
                throw new IOException("Unrecognized saved selections file.");
            int count = SlotCount(reader, MaxSelectionSlots);
            var result = new List<SelectionSlot>(count);
            for (int i = 0; i < count; i++)
            {
                var saved = new SelectionSlot { Name = ReadSlotText(reader) };
                int areas = SlotCount(reader, MaxSlotBindings);
                for (int j = 0; j < areas; j++)
                {
                    var area = new SlotArea { Width = SlotCount(reader, SelectionTransferMaxTextureSide), Height = SlotCount(reader, SelectionTransferMaxTextureSide) };
                    if (!ValidSelectionTransferSize(area.Width, area.Height)) throw new IOException("Invalid saved selection dimensions.");
                    int pixels = area.Width * area.Height;
                    area.Count = SlotCount(reader, pixels);
                    area.ByBrush = reader.ReadBoolean(); area.ByColor = reader.ReadBoolean();
                    int keys = SlotCount(reader, MaxSlotBindings);
                    if (keys == 0) throw new IOException("Missing saved selection target.");
                    for (int k = 0; k < keys; k++) area.TextureKeys.Add(ReadSlotKey(reader));

                    int bytes = SlotCount(reader, 2 * pixels);
                    RequireSlotBytes(reader, bytes);
                    if (bytes != 0)
                    {
                        area.Packed = reader.ReadBytes(bytes);
                        if (area.Packed.Length != bytes) throw new EndOfStreamException();
                        SelectionPack.Validate(area.Packed, pixels, area.Count);
                    }
                    else if (area.Count != 0) throw new IOException("Missing saved selection pixels.");
                    saved.Bytes += bytes;
                    int bindings = SlotCount(reader, MaxSlotBindings);
                    for (int k = 0; k < bindings; k++)
                    {
                        var binding = new SlotBinding { TargetKey = ReadSlotKey(reader), Mapping = SelectionTransferMapping.ReadFrom(reader) };
                        area.Bindings.Add(binding);
                        int[] faces = ReadSlotInts(reader, binding.Mapping.FaceCount, false);
                        foreach (int face in faces)
                            if (face < 0 || face >= binding.Mapping.FaceCount) throw new IOException("Invalid saved selection face.");
                        saved.Faces.Add(new SlotFaces { Binding = binding, Faces = faces });
                        saved.Bytes += binding.Mapping.RetainedBytes + 4L * faces.Length;
                    }
                    saved.Areas.Add(area);
                }
                result.Add(saved);
            }
            if (input.Position != input.Length) throw new IOException("Unexpected data after saved selections.");
            return result;
        }

        private static void WriteSlotText(BinaryWriter writer, string value)
        {
            byte[] encoded = SlotUtf8.GetBytes(value ?? "");
            if (encoded.Length > 256) throw new IOException("Saved selection name or identity is too long.");
            writer.Write((ushort)encoded.Length); writer.Write(encoded);
        }

        private static string ReadSlotText(BinaryReader reader)
        {
            int count = reader.ReadUInt16();
            if (count > 256) throw new IOException("Invalid saved selection name or identity.");
            var bytes = reader.ReadBytes(count);
            if (bytes.Length != count) throw new EndOfStreamException();
            return SlotUtf8.GetString(bytes);
        }

        private static string ReadSlotKey(BinaryReader reader)
        {
            string key = ReadSlotText(reader);
            if (key.Length == 0) throw new IOException("Empty saved selection identity.");
            return key;
        }

        private static int SlotCount(BinaryReader reader, int maximum)
        {
            int count = reader.ReadInt32();
            if (count < 0 || count > maximum) throw new IOException("Invalid saved selection size.");
            return count;
        }

        private static void RequireSlotBytes(BinaryReader reader, long count)
        {
            if (count > reader.BaseStream.Length - reader.BaseStream.Position) throw new EndOfStreamException();
        }

        private static void WriteSlotInts(BinaryWriter writer, int[] values)
        {
            writer.Write(values == null ? -1 : values.Length);
            if (values != null) foreach (int value in values) writer.Write(value);
        }

        private static int[] ReadSlotInts(BinaryReader reader, int maximum, bool nullable)
        {
            int count = reader.ReadInt32();
            if (count == -1 && nullable) return null;
            if (count < 0 || count > maximum) throw new IOException("Invalid saved selection mesh data.");
            RequireSlotBytes(reader, count * 4L);
            var values = new int[count];
            for (int i = 0; i < count; i++) values[i] = reader.ReadInt32();
            return values;
        }
    }
}

