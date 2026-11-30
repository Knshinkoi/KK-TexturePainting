using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class MultiMaskLookup
        {
            internal ChaControl Character;
            internal Renderer Piece;
            internal Material Material;
            internal ClothingColorMaskBinding Binding;
            internal float NextCheck;
        }

        private readonly Dictionary<long,MultiMaskLookup> multiMaskLookups = new Dictionary<long,MultiMaskLookup>();

        private ClothingColorMaskBinding MultiMaskBinding(Renderer piece, int index, Material material)
        {
            if (!character || !piece || !material || index < 0) return null;
            long key = ChecklistSlot(piece,index);
            MultiMaskLookup lookup;
            if (!multiMaskLookups.TryGetValue(key, out lookup) || lookup.Piece != piece ||
                lookup.Character != character || lookup.Material != material)
            {
                lookup = new MultiMaskLookup { Character = character, Piece = piece, Material = material };
                multiMaskLookups[key] = lookup;
            }
            else if (Time.realtimeSinceStartup < lookup.NextCheck)
                return lookup.Binding;
            var binding = lookup.Binding;
            if (binding == null || binding.NeedsMakerCheck || !binding.Current(character, piece, index, material))
                lookup.Binding = ClothingColorMaskBinding.Find(character, piece, index, material, binding);
            lookup.NextCheck = Time.realtimeSinceStartup + .25f;
            return lookup.Binding;
        }

        private static string MultiMaskProblem(ClothingColorMaskBinding binding)
        {
            if (binding == null || !binding.CanEdit) return "This slot has no material Color mask or available Maker clothing mask.";
            if (binding.Width > 4096 || binding.Height > 4096) return "This Color mask exceeds the 4096-pixel painting limit.";
            return null;
        }

        private bool CurrentCheckedMaskOwner(MultiPaintTarget item)
        {
            if (!item.Mask.NeedsMakerCheck) return true;
            var live = MultiMaskBinding(item.Renderer, item.Slot, item.Original);
            return live != null && live.Key == item.Mask.Key && live.Mask == item.Source;
        }

        private bool SameMultiMaskOwner(ClothingColorMaskBinding first, Renderer firstPiece, Material firstMat,
            ClothingColorMaskBinding second, Renderer secondPiece, Material secondMat)
        {
            if (first == null || second == null || first.IsMaterialMask != second.IsMaterialMask ||
                first.Mask != second.Mask) return false;
            if (!first.IsMaterialMask) return first.Key == second.Key;
            if (!SameMaterialDestination(firstPiece, firstMat, secondPiece, secondMat)) return false;
            if (first.HasSource) return true;
            // Without an assigned mask each material starts at its own main texture's resolution.
            int w1, h1, w2, h2;
            BlankColorMaskSize(firstMat, out w1, out h1);
            BlankColorMaskSize(secondMat, out w2, out h2);
            return w1 == w2 && h1 == h2;
        }

        private static void BlankColorMaskSize(Material material, out int width, out int height)
        {
            Texture main = AssignedPaintTexture(material, "_MainTex");
            bool match = main && main != Texture2D.blackTexture && main != Texture2D.whiteTexture;
            width = match ? main.width : 1024;
            height = match ? main.height : 1024;
            int longest = Math.Max(width, height);
            if (longest <= 4096) return;
            width = Math.Max(1, (int)Math.Round(width * 4096.0 / longest));
            height = Math.Max(1, (int)Math.Round(height * 4096.0 / longest));
        }

        private bool ResolveCheckedMaskRival(Renderer piece, int index, Material material, ClothingColorMaskBinding mask, Action retry)
        {
            foreach (var row in EquippedChecklistRows())
            {
                if (!row.Checked || !row.Renderer || row.Renderer == piece && row.Info.Slot == index || !StillEquipped(row)) continue;
                var otherMaterial = MultiOriginalMaterial(row.Renderer, row.Info.Slot);
                var other = MultiMaskBinding(row.Renderer, row.Info.Slot, otherMaterial);
                if (!SameMultiMaskOwner(mask, piece, material, other, row.Renderer, otherMaterial)) continue;
                if (ResolveProjectRival(row.Renderer, row.Info.Slot, otherMaterial, ClothingMaskProperty, retry)) return true;
            }
            return false;
        }

        private DocumentEntry OpenMultiMaskOwner(Renderer piece, int index, Material material, ClothingColorMaskBinding mask)
        {
            DocumentEntry found = null;
            foreach (var entry in documents.Values)
            {
                if (entry.Document == null || entry.Document.Property != ClothingMaskProperty ||
                    !entry.Renderer || entry.Renderer == piece && entry.Slot == index ||
                    !OwnsPaintTransform(entry.Renderer.transform)) continue;
                var original = MultiOriginalMaterial(entry.Renderer, entry.Slot);
                var other = MultiMaskBinding(entry.Renderer, entry.Slot, original);
                DocumentEntry current;
                if (!SameMultiMaskOwner(mask, piece, material, other, entry.Renderer, original) ||
                    !documents.TryGetValue(MaskDocumentKey(other), out current) || current.Document != entry.Document) continue;
                if (entry.SourceError != null) throw new InvalidOperationException(entry.SourceError);
                if (found == null || found.Document == entry.Document) { found = entry; continue; }
                if (!PristineMultiDocument(entry.Document))
                {
                    if (!PristineMultiDocument(found.Document))
                        throw new InvalidOperationException("Two open Color mask edits match this material. Save and close one set before painting them together.");
                    found = entry;
                }
            }
            return found;
        }

        private DocumentEntry BindMultiMask(Renderer piece, int index, Material material,
            ClothingColorMaskBinding mask, bool revealAccessory)
        {
            string key = MaskDocumentKey(mask);
            var tex = mask.Mask;
            BindReturningProjectTarget(piece, index, material, ClothingMaskProperty, key, tex);
            DocumentEntry own;
            documents.TryGetValue(key, out own);
            DocumentEntry shared = null;
            foreach (var peer in multiTargets)
            {
                if (!SameMultiMaskOwner(mask, piece, material, peer.Mask, peer.Renderer, peer.Original)) continue;
                if (!documents.TryGetValue(MaskDocumentKey(peer.Mask), out shared) || shared.Document != peer.Document)
                    throw new InvalidOperationException("The shared Color mask changed. Recheck the painting targets.");
                break;
            }
            if (own == null && shared == null) shared = OpenMultiMaskOwner(piece, index, material, mask);
            if (own == null && ResolveProjectRival(piece, index, material, ClothingMaskProperty,
                delegate { ApplyMultiTarget(piece, index, true, revealAccessory); })) return null;
            if (own == null) documents.TryGetValue(key, out own);
            if (shared != null && own != null && own.Document != shared.Document)
            {
                // An open 2D document, or an independently edited mask, must never be replaced under the user.
                bool hasOtherOwner = false;
                foreach (var pair in documents)
                    if (pair.Key != key && pair.Value.Document == own.Document) { hasOtherOwner = true; break; }
                if (hasOtherOwner || own.Document == document)
                    throw new InvalidOperationException("These slots have separate Color mask edits. Save and close one set before painting them together.");
                JoinPristineMultiEntry(key, tex, own, shared);
                own = null;
            }
            if (own != null)
            {
                // One Maker generator may own several renderers with the very same runtime key.
                RegisterProjectTexture(own, piece, index, material, ClothingMaskProperty);
                return own;
            }
            if (shared != null)
                return AttachSharedMaterial(shared, piece, index, material, ClothingMaskProperty, key);
            int width, height;
            if (tex) { width = tex.width; height = tex.height; }
            else BlankColorMaskSize(material, out width, out height);
            EnsureDocumentBudget(width, height);
            byte[] pixels = tex ? ReadPaintPixels(tex) : new byte[width * height * 4];
            if (!tex) for (int a = 3; a < pixels.Length; a += 4) pixels[a] = 255;
            var working = new TexturePaintDocument(width, height, pixels, mask.EditIdentity, ClothingMaskProperty, true);
            var entry = new DocumentEntry { Document = working, Renderer = piece, Slot = index, ObservedMask = mask };
            RegisterDocumentBudget(working);
            RegisterProjectTexture(entry, piece, index, material, ClothingMaskProperty);
            documents.Add(key, entry);
            return entry;
        }

        private bool MixedMaskSwatches
        {
            get
            {
                if (!PaintAcrossCheckedMeshes || mode != ClothingMaskMode || activeMaskBinding == null) return false;
                foreach (var item in multiTargets)
                    if (item.Mask != null && (item.Mask.IsMaterialMask != activeMaskBinding.IsMaterialMask ||
                        item.Mask.RedUsesFourthColor != activeMaskBinding.RedUsesFourthColor)) return true;
                return false;
            }
        }
    }
}
