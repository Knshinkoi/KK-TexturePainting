using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace ClothingFitPreview
{
    // Studio normally releases makeup and color-mask inputs immediately after baking
    // the skin. Run KK's own lookup with a private generator and private update flags.
    // The real generator, renderer material, card settings and queued updates are untouched.
    internal sealed class StudioSkinInputs
    {
        private readonly CustomTextureControl generator;
        private readonly bool[] textureFlags, colorFlags, layoutFlags;
        [ThreadStatic] private static StudioSkinInputs current;
        private static bool bodyReady, faceReady;
        private const BindingFlags Methods = BindingFlags.Static | BindingFlags.NonPublic;

        private StudioSkinInputs(ChaControl character, bool body, Material material, Texture source, bool fromCard)
        {
            generator = new CustomTextureControl(character.transform);
            typeof(CustomTextureCreate).GetProperty("CreateInitEnd").GetSetMethod(true).Invoke(generator, new object[] { true });
            typeof(CustomTextureCreate).GetField("matCreate", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(generator, material);
            generator.SetMainTexture(source);
            textureFlags = new bool[(body ? character.updateCMBodyTex : character.updateCMFaceTex).Length];
            colorFlags = new bool[(body ? character.updateCMBodyColor : character.updateCMFaceColor).Length];
            layoutFlags = new bool[(body ? character.updateCMBodyLayout : character.updateCMFaceLayout).Length];
            // ReleaseBody/FaceCustomTexture clears material slots but retains texMain.
            // Keep the actual source, including custom skins supplied by other plugins.
            // Colors and layout also survive release, including changes by other skin mods.
            for (int i = source && !fromCard ? 1 : 0; i < textureFlags.Length; ++i) textureFlags[i] = true;
            if (fromCard)
            {
                for (int i = 0; i < colorFlags.Length; ++i) colorFlags[i] = true;
                for (int i = 0; i < layoutFlags.Length; ++i) layoutFlags[i] = true;
            }
        }

        internal static Texture Restore(ChaControl character, bool body, Material material, Texture source, FieldInfo sourceField)
        {
            return RestoreInputs(character, body, material, source, sourceField, false);
        }

        internal static Texture RestoreInputs(ChaControl character, bool body, Material material, Texture source, FieldInfo sourceField, bool fromCard)
        {
            if (!fromCard && (!character.releaseCustomInputTexture ||
                (source && (!material.HasProperty("_ColorMask") || material.GetTexture("_ColorMask"))))) return source;
            if (current != null) throw new InvalidOperationException("The character skin inputs are already being prepared.");
            try
            {
                if (body && !bodyReady) { PrepareMethod("CreateBodyTexture", "LoadBody"); bodyReady = true; }
                if (!body && !faceReady) { PrepareMethod("CreateFaceTexture", "LoadFace"); faceReady = true; }
                current = new StudioSkinInputs(character, body, material, source, fromCard);
                bool ok = body ? LoadBody(character) : LoadFace(character);
                var result = sourceField.GetValue(current.generator) as Texture;
                if (!ok || !result) throw new InvalidOperationException("The skin textures could not be loaded.");
                return result;
            }
            catch (Exception ex)
            {
                throw new SkinCaptureMismatchException("Studio's released skin inputs could not be restored privately: " + ex.GetBaseException().Message);
            }
            finally { current = null; }
        }

        private static void PrepareMethod(string gameName, string standInName)
        {
            var type = typeof(StudioSkinInputs);
            var game = typeof(ChaControl).GetMethod(gameName, Type.EmptyTypes);
            Harmony.ReversePatch(game, new HarmonyMethod(type.GetMethod(standInName, Methods)),
                type.GetMethod("RedirectInputs", Methods), null);
        }

        // The original KK method reads outfit and character settings and loads their
        // assets. Redirect its writes to private data; skip its final draw and release.
        private static IEnumerable<CodeInstruction> RedirectInputs(IEnumerable<CodeInstruction> instructions)
        {
            bool redirectedGenerator = false, redirectedDraw = false;
            foreach (var instruction in instructions)
            {
                var call = instruction.operand as MethodInfo;
                if (instruction.opcode == OpCodes.Stsfld || (instruction.opcode == OpCodes.Stfld &&
                    ((FieldInfo)instruction.operand).DeclaringType != typeof(Vector4)))
                    throw new NotSupportedException("The installed skin builder writes unrecognized game state.");
                string replacement = null;
                if (call != null)
                {
                    switch (call.Name)
                    {
                        case "get_customTexCtrlBody": case "get_customTexCtrlFace": replacement = "Generator"; redirectedGenerator = true; break;
                        case "get_updateCMBodyTex": case "get_updateCMFaceTex": replacement = "Textures"; break;
                        case "get_updateCMBodyColor": case "get_updateCMFaceColor": replacement = "Colors"; break;
                        case "get_updateCMBodyLayout": case "get_updateCMFaceLayout": replacement = "Layout"; break;
                        case "SetNewCreateTexture": replacement = "InputsReady"; redirectedDraw = true; break;
                        case "get_releaseCustomInputTexture": replacement = "KeepInputs"; break;
                        case "ReleaseBodyCustomTexture": case "ReleaseFaceCustomTexture": replacement = "SkipLiveRelease"; break;
                        default:
                            if (!KnownSkinInputCall(call))
                                throw new NotSupportedException("Unrecognized skin builder operation " + call.Name + ".");
                            break;
                    }
                }
                if (replacement != null)
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = typeof(StudioSkinInputs).GetMethod(replacement, Methods);
                }
                yield return instruction;
            }
            if (!redirectedGenerator || !redirectedDraw) throw new NotSupportedException("The installed skin builder has changed.");
        }

        private static bool KnownSkinInputCall(MethodInfo call)
        {
            var name = call.Name;
            if (name.StartsWith("get_", StringComparison.Ordinal))
                return !name.StartsWith("get_updateCM", StringComparison.Ordinal) && !name.StartsWith("get_customTex", StringComparison.Ordinal);
            if (name.StartsWith("op_", StringComparison.Ordinal)) return true;
            var type = call.DeclaringType;
            return (type == typeof(CustomTextureCreate) && (name == "SetMainTexture" || name == "SetTexture" || name == "SetColor" || name == "SetVector4")) ||
                (type == typeof(ChaControl) && name == "SetCreateTexture") || (type == typeof(CommonLib) && name == "LoadAsset") ||
                (type == typeof(Manager.Character) && name == "AddLoadAssetBundle") || (type == typeof(ChaListControl) && name == "GetListInfo") ||
                (type == typeof(ListInfoBase) && (name == "GetInfo" || name == "GetInfoFloat")) ||
                (type == typeof(GameObject) && name == "GetComponent") || (type == typeof(string) && name == "Concat") ||
                (type == typeof(Mathf) && name == "Lerp");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool LoadBody(ChaControl character) { throw new NotSupportedException(); }
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool LoadFace(ChaControl character) { throw new NotSupportedException(); }
        private static CustomTextureControl Generator(ChaInfo owner) { return current.generator; }
        private static bool[] Textures(ChaControl owner) { return current.textureFlags; }
        private static bool[] Colors(ChaControl owner) { return current.colorFlags; }
        private static bool[] Layout(ChaControl owner) { return current.layoutFlags; }
        private static bool InputsReady(CustomTextureControl unused) { return true; }
        private static bool SkipLiveRelease(ChaControl owner) { return true; }
        private static bool KeepInputs(ChaInfo owner) { return false; }
    }
}
