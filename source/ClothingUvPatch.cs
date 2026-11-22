using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ClothingFitPreview
{
    // Each card entry contains only the indices moved and their original/new UVs.
    // Original UVs also prevent a replacement mesh with a different layout from
    // accidentally receiving edits just because its triangle indices happen to match.
    internal static class ClothingUvPatch
    {
        private static bool Finite(Vector2 value)
        {
            return !float.IsNaN(value.x) && !float.IsNaN(value.y) &&
                !float.IsInfinity(value.x) && !float.IsInfinity(value.y);
        }

        internal static bool Equal(Vector2 a, Vector2 b) { return a.x == b.x && a.y == b.y; }

        internal static byte[] Encode(Vector2[] original, Vector2[] edited)
        {
            if (original == null || edited == null || original.Length != edited.Length)
                throw new InvalidOperationException("The clothing mesh changed. Choose its UVs again.");
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(original.Length);
                for (int i = 0; i < original.Length; i++)
                {
                    if (Equal(original[i], edited[i])) continue;
                    if (!Finite(original[i]) || !Finite(edited[i])) throw new InvalidOperationException("A UV position is invalid.");
                    writer.Write(i);
                    writer.Write(original[i].x); writer.Write(original[i].y);
                    writer.Write(edited[i].x); writer.Write(edited[i].y);
                }
                return stream.Length == 4 ? null : stream.ToArray();
            }
        }

        internal static bool TryLoadedLayout(Vector2[] source, byte[] current, byte[] loaded, out Vector2[] values)
        {
            values=source;
            if(current!=null && !TryApply(current,values,true,out values)) return false;
            return loaded==null || TryApply(loaded,values,false,out values);
        }

        internal static bool TryApply(byte[] bytes, Vector2[] input, bool restoreOriginal, out Vector2[] result)
        { return TryApplyCore(bytes, input, restoreOriginal, false, out result); }

        internal static bool TryApplyToOriginal(byte[] bytes, Vector2[] input, out Vector2[] result)
        { return TryApplyCore(bytes, input, false, true, out result); }

        private static bool TryApplyCore(byte[] bytes, Vector2[] input, bool restoreOriginal, bool requireOriginal, out Vector2[] result)
        {
            result = null;
            if (input == null || bytes == null || bytes.Length < 24 || (bytes.Length - 4) % 20 != 0 ||
                (bytes.Length - 4) / 20 > input.Length) return false;
            using (var reader = new BinaryReader(new MemoryStream(bytes, false)))
            {
                if (reader.ReadInt32() != input.Length) return false;
                var values = (Vector2[])input.Clone();
                int previous = -1;
                while (reader.BaseStream.Position < bytes.Length)
                {
                    int index = reader.ReadInt32();
                    if (index <= previous || index >= values.Length) return false;
                    var original = new Vector2(reader.ReadSingle(), reader.ReadSingle());
                    var edited = new Vector2(reader.ReadSingle(), reader.ReadSingle());
                    if (!Finite(original) || !Finite(edited) ||
                        !(Equal(input[index], original) || (!requireOriginal && Equal(input[index], edited)))) return false;
                    values[index] = restoreOriginal ? original : edited;
                    previous = index;
                }
                result = values;
                return true;
            }
        }
    }
}
