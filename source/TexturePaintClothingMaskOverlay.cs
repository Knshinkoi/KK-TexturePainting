using System;
using System.Reflection;
using UnityEngine;

namespace ClothingFitPreview
{
    // Optional KCOX bridge for a character whose generator was released.
    // Never asks KCOX to create a record, refresh a renderer, or write a card.
    internal static class ReleasedColorMaskSource
    {
        private static readonly Assembly OverlayAssembly = FindOverlayAssembly();
        internal static readonly Type Controller = OverlayAssembly == null ? null : OverlayAssembly.GetType("KoiClothesOverlayX.KoiClothesOverlayController", false);
        private static Assembly FindOverlayAssembly()
        {
            // Query loaded plugins only; do not load an optional dependency by name.
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                if (assembly.GetName().Name == PaintGameTarget.ModPrefix+"OverlayMods") return assembly;
            return null;
        }
        private static readonly MethodInfo GarmentId = Method("GetClothesIdFromKind", typeof(bool), typeof(int));
        private static readonly MethodInfo MaskId = Method("MakeColormaskId", typeof(string));
        private static readonly MethodInfo OverrideId = Method("MakeOverrideId", typeof(string));
        private static readonly MethodInfo Read = Method("GetOverlayTex", typeof(string), typeof(bool));
        private static readonly PropertyInfo Image = Read == null ? null : Read.ReturnType.GetProperty("Texture", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        private static readonly MethodInfo IsEmpty = Read == null ? null : Read.ReturnType.GetMethod("IsEmpty", Type.EmptyTypes);
        private static MethodInfo Method(string name, params Type[] parameters)
        {
            return Controller == null ? null : Controller.GetMethod(name, BindingFlags.Static | BindingFlags.Instance |
                BindingFlags.Public | BindingFlags.NonPublic, null, parameters, null);
        }

        internal static bool HasFinalOverlay(ChaControl who, bool sub, int kind)
        {
            if (Controller == null) return OverlayAssembly != null;
            var controller = who.GetComponent(Controller);
            if (!controller) return false;
            if (GarmentId == null || OverrideId == null || Read == null || IsEmpty == null) return true;
            try
            {
                var id = GarmentId.Invoke(null, new object[] { !sub, kind }) as string;
                if (string.IsNullOrEmpty(id)) return true;
                var extra = Read.Invoke(controller, new object[] { id, false });
                if (extra != null && !(bool)IsEmpty.Invoke(extra, null)) return true;
                var key = OverrideId.Invoke(null, new object[] { id });
                var replacement = Read.Invoke(controller, new object[] { key, false });
                return replacement != null && !(bool)IsEmpty.Invoke(replacement, null);
            }
            catch (TargetInvocationException) { return true; }
        }

        internal static Texture GetOverride(ChaControl who, bool sub, int kind)
        {
            if (Controller == null)
            {
                if (OverlayAssembly != null) throw new InvalidOperationException("The installed Clothes Overlay API is unavailable. Open this garment in Maker to read its active color mask.");
                return null;
            }
            var controller = who.GetComponent(Controller);
            if (!controller) return null;
            if (GarmentId == null || MaskId == null || Read == null || Image == null)
                throw new InvalidOperationException("This Clothes Overlay version cannot provide its active color mask. Open the garment in Maker to read its live mask.");
            try
            {
                var garmentId = GarmentId.Invoke(null, new object[] { !sub, kind }) as string;
                if (string.IsNullOrEmpty(garmentId)) throw new InvalidOperationException("Unknown clothing part for Clothes Overlay.");
                var key = MaskId.Invoke(null, new object[] { garmentId });
                var data = Read.Invoke(controller, new object[] { key, false });
                return data == null ? null : Image.GetValue(data, null) as Texture;
            }
            catch (TargetInvocationException ex)
            {
                throw new InvalidOperationException("Could not read this garment's Clothes Overlay color mask. Open it in Maker or refresh the texture.", ex.InnerException ?? ex);
            }
        }
    }
}
