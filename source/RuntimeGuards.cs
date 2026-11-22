using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace ClothingFitPreview
{
    internal static class RuntimeGuards
    {
        internal const BindingFlags Members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        internal static FieldInfo Field(Type type, string name)
        {
            for (Type t = type; t != null; t = t.BaseType)
            {
                FieldInfo field = t.GetField(name, Members | BindingFlags.DeclaredOnly);
                if (field != null) return field;
            }
            return null;
        }

        internal static bool HasType(Type type, params string[] names)
        {
            for (Type t = type; t != null; t = t.BaseType)
                foreach (string name in names) if (t.FullName == name) return true;
            return false;
        }

        internal static List<Transform> ClothingRoots(ChaControl character)
        {
            var roots = new List<Transform>();
            if (!character) return roots;
            // ChaInfo.objClothes is the game's authoritative slot array, including
            // bra, shorts, gloves, pantyhose, socks and shoes. Names are not categories.
            GameObject[] slots = character.objClothes;
            if (slots != null) foreach (GameObject slot in slots)
                if (slot && slot.transform.IsChildOf(character.transform) && !roots.Contains(slot.transform)) roots.Add(slot.transform);
            return roots;
        }

        internal static bool IsClothingRenderer(SkinnedMeshRenderer renderer, ChaControl character)
        {
            if (!renderer || !character || !renderer.sharedMesh || !renderer.transform.IsChildOf(character.transform)) return false;
            for (Transform t = renderer.transform; t && t != character.transform; t = t.parent)
                if (t.name.StartsWith("Highlight_", StringComparison.OrdinalIgnoreCase) || t.name.StartsWith("CF Highlight", StringComparison.OrdinalIgnoreCase)) return false;
            foreach (Transform root in ClothingRoots(character))
                if (renderer.transform == root || renderer.transform.IsChildOf(root)) return true;
            // Keep the verified legacy hierarchy as a fallback while slot arrays load.
            for (Transform t = renderer.transform; t && t != character.transform; t = t.parent)
                if (t.name.StartsWith("ct_clothes", StringComparison.Ordinal)) return true;
            return false;
        }

        // Fit uses authoritative clothing AND accessory slots. Keep the older
        // clothing-only predicate for source loading and legacy combine callers.
        internal static List<Transform> FitRoots(ChaControl character)
        {
            var roots = new List<Transform>();
            if (!character) return roots;
            AddFitRoots(roots, character.objClothes, character);
            AddFitRoots(roots, character.objAccessory, character);
            return roots;
        }

        private static void AddFitRoots(List<Transform> roots, GameObject[] slots, ChaControl character)
        {
            if (slots == null) return;
            foreach (GameObject slot in slots)
                if (IsCharacterSlotRoot(slot, character) && !roots.Contains(slot.transform))
                    roots.Add(slot.transform);
        }

        private static bool IsCharacterSlotRoot(GameObject slot, ChaControl character)
        {
            return slot && slot != character.objBody && slot != character.objHead &&
                slot.transform != character.transform && slot.transform.IsChildOf(character.transform);
        }

        internal static void CollectAccessoryPhysicsRoots(ChaControl character, HashSet<Transform> roots)
        {
            roots.Clear();
            if (!character) return;

            // Preserve the native slots and include extended slots exposed by KKAPI.
            if (character.objAccessory != null)
                foreach (GameObject slot in character.objAccessory)
                    if (IsCharacterSlotRoot(slot, character)) roots.Add(slot.transform);

            var accessories = KKAPI.Maker.AccessoriesApi.GetAccessoryObjects(character);
            if (accessories != null)
                foreach (GameObject slot in accessories)
                    if (IsCharacterSlotRoot(slot, character)) roots.Add(slot.transform);
        }

        private static bool FitCandidate(SkinnedMeshRenderer renderer, ChaControl character)
        {
            if (!renderer || !character || !renderer.sharedMesh || renderer == character.rendBody ||
                renderer == character.rendFace || !renderer.transform.IsChildOf(character.transform)) return false;
            for (Transform t = renderer.transform; t && t != character.transform; t = t.parent)
                if (t.name.StartsWith("Highlight_", StringComparison.OrdinalIgnoreCase) ||
                    t.name.StartsWith("CF Highlight", StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        internal static bool IsAccessoryRenderer(SkinnedMeshRenderer renderer, ChaControl character)
        {
            if (!FitCandidate(renderer, character)) return false;
            var roots = new List<Transform>(); AddFitRoots(roots, character.objAccessory, character);
            foreach (Transform root in roots) if (renderer.transform.IsChildOf(root)) return true;
            return false;
        }

        internal static bool IsFitRenderer(SkinnedMeshRenderer renderer, ChaControl character)
        {
            if (!FitCandidate(renderer, character)) return false;
            // Slot ownership comes first: accessories may attach below the head
            // or body, and a wig explicitly equipped in a slot is an accessory.
            foreach (Transform root in FitRoots(character))
                if (renderer.transform.IsChildOf(root)) return true;
            // Do not let legacy hierarchy names classify face/body/hair pieces.
            if ((character.objBody && renderer.transform.IsChildOf(character.objBody.transform)) ||
                (character.objHead && renderer.transform.IsChildOf(character.objHead.transform))) return false;
            if (character.objHair != null) foreach (GameObject hair in character.objHair)
                if (hair && renderer.transform.IsChildOf(hair.transform)) return false;
            for (Transform t = renderer.transform; t && t != character.transform; t = t.parent)
                if (t.name.StartsWith("ct_clothes", StringComparison.Ordinal)) return true;
            return false;
        }
    }

    // Scoped input gates, rather than disabling camera behaviours. Real Koikatsu
    // controllers consult these delegates in LateUpdate; their normal camera updates
    // and other plugins remain operational. Several UI owners can overlap safely.
    internal static class CameraInputGuard
    {
        private sealed class Gate
        {
            internal MonoBehaviour Controller;
            internal FieldInfo Field;
            internal Delegate Previous, Installed;
            internal bool Active, BlockValue;
            public bool Invoke()
            {
                if (Active) return BlockValue;
                return Previous == null ? !BlockValue : (bool)Previous.DynamicInvoke(null);
            }
            internal void Restore()
            {
                Active = false;
                if (Controller && object.Equals(Field.GetValue(Controller), Installed)) Field.SetValue(Controller, Previous);
            }
        }

        private static readonly HashSet<object> Owners = new HashSet<object>();
        private static readonly List<Gate> Gates = new List<Gate>();
        private static int scannedFrame = -1;
        private static int discoveredFrame = -1;
        private static bool regated = true; // By Claude (0.43.43): kept controllers re-gated for this hold

        internal static int OwnerCount { get { return Owners.Count; } }
        internal static int GateCount { get { return Gates.Count; } }
        internal static bool HasOwner(object owner) { return owner != null && Owners.Contains(owner); }

        internal static void Set(object owner, bool held)
        {
            if (owner == null) throw new ArgumentNullException("owner");
            if (!held) { Release(owner); return; }
            // By Claude (0.43.43): the found controllers are kept between holds (see Refresh).
            if (Owners.Add(owner) && Owners.Count == 1) { scannedFrame = -1; }
            Refresh();
        }

        internal static void Release(object owner)
        {
            if (owner == null || !Owners.Remove(owner) || Owners.Count != 0) return;
            foreach (Gate gate in Gates) gate.Restore();
            Gates.Clear();
            // By Claude (0.43.43): keep the controllers found; releasing the camera (Alt)
            // and taking it back used to search the whole scene again (~66 ms) each time.
            scannedFrame = -1; regated = false;
        }

        internal static void Refresh()
        {
            if (Owners.Count == 0 || scannedFrame == Time.frameCount) return;
            scannedFrame = Time.frameCount;
            // Other UI systems may replace input delegates while we own the mouse.
            // Maintain known gates cheaply; discover newly spawned cameras less often.
            // By Claude (0.41.10): only reinstall a gate whose delegate was replaced;
            // reinstalling each frame repeated the reflection lookups for nothing.
            for (int i = Gates.Count - 1; i >= 0; i--)
            {
                Gate gate = Gates[i];
                if (gate.Controller && !object.Equals(gate.Field.GetValue(gate.Controller), gate.Installed))
                    Install(gate.Controller, gate.Field.Name, gate.BlockValue);
            }
            // By Claude (0.41.11): camera controllers live for the whole maker
            // session, so the ones found are kept. Search again only when one of
            // them is gone, or every 300 frames while none has been found yet.
            // (A search costs 30-50 ms in the character maker.)
            bool lost = false;
            foreach (MonoBehaviour known in knownControllers) if (!known) { lost = true; break; }
            // By Claude (0.43.43): taking the camera back: re-gate the kept controllers.
            if (!lost && knownControllers.Count > 0 && !regated)
            {
                regated = true;
                foreach (MonoBehaviour known in knownControllers) InstallGates(known);
                return;
            }
            if (!lost && knownControllers.Count > 0 && discoveredFrame >= 0) return;
            if (discoveredFrame >= 0 && !lost && (knownControllers.Count > 0 || Time.frameCount - discoveredFrame < 300)) return;
            discoveredFrame = Time.frameCount; regated = true;
            knownControllers.Clear();
            // Find active camera controller instances, including subclasses. Do not
            // disable components by loose "camera" name matching or touch render cameras.
            // By Claude (0.41.10): ask Unity for the controller types only, instead of
            // every MonoBehaviour in the scene (up to 41 ms in the character maker).
            foreach (MonoBehaviour behaviour in CameraControllers())
            {
                if (!behaviour || !RuntimeGuards.HasType(behaviour.GetType(), "BaseCameraControl", "BaseCameraControl_Ver2", "Studio.CameraControl")) continue;
                knownControllers.Add(behaviour);
                InstallGates(behaviour);
            }
        }

        private static void InstallGates(MonoBehaviour behaviour)
        {
            Install(behaviour, "NoCtrlCondition", true);
            Install(behaviour, "noCtrlCondition", true);
            Install(behaviour, "ZoomCondition", false);
            Install(behaviour, "zoomCondition", false);
            Install(behaviour, "KeyCondition", false);
            Install(behaviour, "keyCondition", false);
        }

        private static List<Type> controllerTypes;
        private static readonly List<MonoBehaviour> knownControllers = new List<MonoBehaviour>();
        private static IEnumerable<MonoBehaviour> CameraControllers()
        {
            if (controllerTypes == null)
            {
                controllerTypes = new List<Type>();
                foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                    foreach (string name in new[] { "BaseCameraControl", "BaseCameraControl_Ver2", "Studio.CameraControl" })
                    {
                        Type type = null;
                        try { type = assembly.GetType(name, false); } catch (Exception) { }
                        if (type != null && typeof(MonoBehaviour).IsAssignableFrom(type) && !controllerTypes.Contains(type)) controllerTypes.Add(type);
                    }
            }
            // Types not found: fall back to the full scan the guard always used.
            if (controllerTypes.Count == 0)
            {
                foreach (MonoBehaviour behaviour in UnityEngine.Object.FindObjectsOfType<MonoBehaviour>()) yield return behaviour;
                yield break;
            }
            var seen = new HashSet<MonoBehaviour>();
            foreach (Type type in controllerTypes)
                foreach (UnityEngine.Object found in UnityEngine.Object.FindObjectsOfType(type))
                {
                    var behaviour = found as MonoBehaviour;
                    if (behaviour && seen.Add(behaviour)) yield return behaviour;
                }
        }

        private static void Install(MonoBehaviour behaviour, string name, bool blockValue)
        {
            FieldInfo field = RuntimeGuards.Field(behaviour.GetType(), name);
            if (field == null || !typeof(Delegate).IsAssignableFrom(field.FieldType)) return;
            MethodInfo invoke = field.FieldType.GetMethod("Invoke");
            if (invoke == null || invoke.ReturnType != typeof(bool) || invoke.GetParameters().Length != 0) return;
            Delegate previous = field.GetValue(behaviour) as Delegate;
            for (int i = Gates.Count - 1; i >= 0; i--)
            {
                Gate gate = Gates[i];
                if (gate.Controller != behaviour || !gate.Field.Equals(field)) continue;
                if (object.Equals(gate.Installed, previous)) return;
                // A game UI replaced this gate. Retire the old wrapper immediately
                // even if another plugin retained it; never accumulate one per frame.
                gate.Active = false;
                Gates.RemoveAt(i);
            }
            var item = new Gate { Controller = behaviour, Field = field, Previous = previous, BlockValue = blockValue, Active = true };
            item.Installed = Delegate.CreateDelegate(field.FieldType, item, typeof(Gate).GetMethod("Invoke"));
            Gates.Add(item);
            field.SetValue(behaviour, item.Installed);
        }
    }

    // One preparation lifetime only. No attached component, hook, coroutine, or
    // permanent pose/physics owner remains after Dispose.
    // Unity updates skinned rendering before camera pre-cull. Restoring only in
    // pre-cull can make BakeMesh see held bones while the visible renderer uses
    // the game's reset pose. Run after ordinary game/physics LateUpdate work.
    [DefaultExecutionOrder(32000)]
    internal sealed class EditingPoseLateDriver : MonoBehaviour
    {
        internal Action RestorePose;
        private void LateUpdate() { if (RestorePose != null) RestorePose(); }
    }

    internal sealed class ClothingDynamicsFreeze : IDisposable
    {
        private sealed class ComponentState { internal MonoBehaviour Component; internal bool Enabled; }
        private sealed class Pose
        {
            internal Transform Transform;
            internal Vector3 Position, Scale;
            internal Quaternion Rotation;
            internal void Restore()
            {
                if (!Transform) return;
                Transform.localPosition = Position;
                Transform.localRotation = Rotation;
                Transform.localScale = Scale;
            }
        }
        private readonly List<ComponentState> components = new List<ComponentState>();
        private readonly List<Pose> poses = new List<Pose>();
        private EditingPoseLateDriver lateDriver;
        private Exception lateFailure;
        private bool disposed;
        internal int Count { get { return components.Count; } }

        internal static ClothingDynamicsFreeze Acquire(ChaControl character, IEnumerable<SkinnedMeshRenderer> selected)
        { return Acquire(character, selected, false, false, null); }

        internal static ClothingDynamicsFreeze AcquireForEditing(ChaControl character, IEnumerable<SkinnedMeshRenderer> selected, bool includeBody)
        { return AcquireForEditing(character, selected, includeBody, null); }

        internal static ClothingDynamicsFreeze AcquireForEditing(ChaControl character, IEnumerable<SkinnedMeshRenderer> selected,
            bool includeBody, HashSet<Transform> accessoryRoots)
        { return Acquire(character, selected, true, includeBody, accessoryRoots); }

        private static ClothingDynamicsFreeze Acquire(ChaControl character, IEnumerable<SkinnedMeshRenderer> selected,
            bool editing, bool includeBody, HashSet<Transform> accessoryRoots)
        {
            if (!character) throw new ArgumentNullException("character");
            if (selected == null) throw new ArgumentNullException("selected");
            var result = new ClothingDynamicsFreeze();
            var bones = new HashSet<Transform>();
            var garmentRoots = new HashSet<Transform>();
            List<Transform> allRoots = RuntimeGuards.FitRoots(character);
            foreach (SkinnedMeshRenderer renderer in selected)
            {
                if (!renderer || !RuntimeGuards.IsFitRenderer(renderer, character)) continue;
                foreach (Transform bone in renderer.bones) if (bone) bones.Add(bone);
                foreach (Transform root in allRoots) if (renderer.transform.IsChildOf(root)) garmentRoots.Add(root);
                for (Transform t = renderer.transform; t && t != character.transform; t = t.parent)
                    if (t.name.StartsWith("ct_clothes", StringComparison.Ordinal)) garmentRoots.Add(t);
            }
            var captured = new HashSet<Transform>();
            HashSet<MonoBehaviour> bodyDynamics = editing ? BodyDynamics(character) : new HashSet<MonoBehaviour>();
            try
            {
                foreach (MonoBehaviour component in character.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (!component || !component.enabled || !RuntimeGuards.HasType(component.GetType(), "DynamicBone", "DynamicBone_Ver01", "DynamicBone_Ver02")) continue;
                    bool body = bodyDynamics.Contains(component);
                    if (editing && body && !includeBody) continue;
                    List<Transform> controlled = ControlledTransforms(component);
                    bool relevant = (editing && includeBody && body) ||
                        IsUnderAccessoryPhysicsRoot(component.transform, character.transform, accessoryRoots);
                    if (!relevant) foreach (Transform root in garmentRoots)
                        if (component.transform.IsChildOf(root)) { relevant = true; break; }
                    if (!relevant) foreach (Transform transform in controlled)
                        if (bones.Contains(transform) || IsUnderAccessoryPhysicsRoot(transform, character.transform, accessoryRoots))
                        { relevant = true; break; }
                    if (!relevant) continue;
                    foreach (Transform transform in controlled)
                        if (transform && transform.IsChildOf(character.transform) && captured.Add(transform))
                            result.poses.Add(new Pose { Transform = transform, Position = transform.localPosition, Rotation = transform.localRotation, Scale = transform.localScale });
                    result.components.Add(new ComponentState { Component = component, Enabled = component.enabled });
                }
                // Snapshot every participating chain BEFORE any OnDisable: the game's
                // three DynamicBone implementations reset their chains on disable.
                foreach (ComponentState item in result.components) item.Component.enabled = false;
                result.Hold();
                if (editing && result.components.Count != 0)
                {
                    var host = new GameObject("Clothing Fit held editing pose");
                    host.hideFlags = HideFlags.HideAndDontSave;
                    try
                    {
                        result.lateDriver = host.AddComponent<EditingPoseLateDriver>();
                        result.lateDriver.RestorePose = result.HoldBeforeSkinning;
                    }
                    catch { UnityEngine.Object.Destroy(host); throw; }
                }
                return result;
            }
            catch
            {
                // Cleanup attempts every owned component. Preserve the acquisition
                // failure even if another plugin also throws while being restored.
                try { result.Dispose(); } catch { }
                throw;
            }
        }

        private static bool IsUnderAccessoryPhysicsRoot(Transform node, Transform character, HashSet<Transform> accessoryRoots)
        {
            if (accessoryRoots == null || accessoryRoots.Count == 0) return false;
            for (; node && node != character; node = node.parent)
                if (accessoryRoots.Contains(node)) return true;
            return false;
        }

        private static HashSet<MonoBehaviour> BodyDynamics(ChaControl character)
        {
            var result = new HashSet<MonoBehaviour>();
            // Use the game's explicit BreastL/R and HipL/R registry. A clothing
            // renderer may use these bones too; renderer membership alone must
            // not silently disable body physics when the checkbox is off.
            PropertyInfo property = character.GetType().GetProperty("dictDynamicBoneBust", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            IDictionary registry = property == null ? null : property.GetValue(character, null) as IDictionary;
            if (registry != null) foreach (DictionaryEntry entry in registry)
            {
                string name = entry.Key == null ? "" : entry.Key.ToString();
                if (name != "BreastL" && name != "BreastR" && name != "HipL" && name != "HipR") continue;
                MonoBehaviour component = entry.Value as MonoBehaviour;
                if (component) result.Add(component);
            }
            return result;
        }

        private static List<Transform> ControlledTransforms(MonoBehaviour component)
        {
            var result = new List<Transform>();
            FieldInfo particles = RuntimeGuards.Field(component.GetType(), "m_Particles") ?? RuntimeGuards.Field(component.GetType(), "Particles");
            IEnumerable list = particles == null ? null : particles.GetValue(component) as IEnumerable;
            if (list != null) foreach (object particle in list)
            {
                if (particle == null) continue;
                FieldInfo field = RuntimeGuards.Field(particle.GetType(), "m_Transform") ?? RuntimeGuards.Field(particle.GetType(), "Transform");
                Transform transform = field == null ? null : field.GetValue(particle) as Transform;
                if (transform && !result.Contains(transform)) result.Add(transform);
            }
            if (result.Count == 0)
            {
                FieldInfo field = RuntimeGuards.Field(component.GetType(), "m_Root") ?? RuntimeGuards.Field(component.GetType(), "Root");
                Transform root = field == null ? null : field.GetValue(component) as Transform;
                if (root) result.AddRange(root.GetComponentsInChildren<Transform>(true));
            }
            return result;
        }

        internal void Hold()
        {
            if (disposed) return;
            if (lateFailure != null) throw new InvalidOperationException("The held editing pose could not be restored before rendering.", lateFailure);
            foreach (ComponentState item in components) if (item.Component && item.Component.enabled) item.Component.enabled = false;
            foreach (Pose pose in poses) pose.Restore();
        }

        private void HoldBeforeSkinning()
        {
            try { Hold(); }
            catch (Exception ex)
            {
                // The camera/input owner reports this once and releases the
                // lease. Do not keep throwing from a Unity lifecycle callback.
                lateFailure = ex;
                if (lateDriver) lateDriver.RestorePose = null;
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (lateDriver)
            {
                lateDriver.RestorePose = null;
                UnityEngine.Object.Destroy(lateDriver.gameObject);
                lateDriver = null;
            }
            // Restore the sampled pose before re-enabling: OnEnable seeds particles
            // from that pose instead of replaying stale simulation velocities.
            Exception failure = null;
            try
            {
                foreach (Pose pose in poses)
                    try { pose.Restore(); } catch (Exception ex) { if (failure == null) failure = ex; }
                foreach (ComponentState item in components)
                    try { if (item.Component) item.Component.enabled = item.Enabled; }
                    catch (Exception ex) { if (failure == null) failure = ex; }
            }
            finally { poses.Clear(); components.Clear(); }
            if (failure != null) throw failure;
        }
    }
}
