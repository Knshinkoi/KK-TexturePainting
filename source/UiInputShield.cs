using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;

namespace ClothingFitPreview
{
    // An IMGUI window is invisible to the game's uGUI EventSystem. Give it a
    // raycast surface so uGUI buttons/scroll views behind it cannot also react.
    // No EventSystem, camera, Graphic, Selectable, or game input module is changed.
    internal sealed class UiInputShield : IDisposable
    {
        private GameObject root;
        private WindowPointerRaycaster raycaster;

        // Call in Update while visible, and after a moved/resized GUI.Window.
        // Registration does not depend on a Canvas repaint or an alpha-zero image.
        internal void Sync(Rect window, bool visible, Rect attached)
        {
            Sync(window, visible, attached, new Rect(), new Rect());
        }

        // By Claude (0.43.27): toolbar is the detached Paint toolbar, when shown.
        internal void Sync(Rect window, bool visible, Rect attached, Rect toolbar, Rect toolbarPanel)
        { Sync(window, visible, attached, toolbar, toolbarPanel, new Rect()); }
        // By Claude (0.45.0): plus the floating Paint tools window.
        internal void Sync(Rect window, bool visible, Rect attached, Rect toolbar, Rect toolbarPanel, Rect floating)
        { Sync(window, visible, attached, toolbar, toolbarPanel, floating, new Rect()); }
        // By Claude (0.50.20): plus the floating Layers window.
        internal void Sync(Rect window, bool visible, Rect attached, Rect toolbar, Rect toolbarPanel, Rect floating, Rect floatingLayers)
        { Sync(window, visible, attached, toolbar, toolbarPanel, floating, floatingLayers, new Rect()); }
        // By Claude (0.50.24): plus the reference picture window while it is unlocked.
        internal void Sync(Rect window, bool visible, Rect attached, Rect toolbar, Rect toolbarPanel, Rect floating, Rect floatingLayers, Rect reference)
        { Sync(window, visible, attached, toolbar, toolbarPanel, floating, floatingLayers, reference, new Rect()); }

        internal void Sync(Rect window, bool visible, Rect attached, Rect toolbar, Rect toolbarPanel, Rect floating, Rect floatingLayers, Rect reference, Rect quickColor, Rect customSlots = default(Rect), Rect optionFinder = default(Rect))
        {
            if (!visible) { Dispose(); return; }
            if (!root || !raycaster)
            {
                Dispose();
                var created = new GameObject("CF Window Input Shield");
                created.hideFlags = HideFlags.HideAndDontSave;
                try
                {
                    created.SetActive(false);
                    var shield = created.AddComponent<WindowPointerRaycaster>();
                    shield.Window = window;
                    UnityEngine.Object.DontDestroyOnLoad(created);
                    root = created;
                    raycaster = shield;
                    created.SetActive(true);
                }
                catch
                {
                    created.SetActive(false);
                    UnityEngine.Object.Destroy(created);
                    root = null;
                    raycaster = null;
                    throw;
                }
            }
            raycaster.Window = window;
            raycaster.Attached = attached;
            raycaster.Toolbar = toolbar;
            raycaster.ToolbarPanel = toolbarPanel;
            raycaster.Floating = floating;
            raycaster.FloatingLayers = floatingLayers;
            raycaster.Reference = reference;
            raycaster.QuickColor = quickColor;
            raycaster.CustomSlots = customSlots;
            raycaster.OptionFinder = optionFinder; // By Claude (0.50.283)
        }

        // Run AFTER our controls and painter have processed this OnGUI event.
        // This also consumes unused panel input for later IMGUI callbacks, but
        // cannot retroactively block another plugin's earlier raw-Input polling.
        internal static void ConsumeWindowPointerEvent(Rect window, bool capturedGesture)
        {
            Event current = Event.current;
            if (current == null || !IsPointerEvent(current.type)) return;
            if (capturedGesture || window.Contains(current.mousePosition)) current.Use();
        }

        private static bool IsPointerEvent(EventType type)
        {
            return type == EventType.MouseDown || type == EventType.MouseUp ||
                   type == EventType.MouseDrag || type == EventType.ScrollWheel ||
                   type == EventType.ContextClick;
        }

        public void Dispose()
        {
            // Destroy is deferred by Unity; disable immediately to unregister
            // the raycaster now rather than blocking the remainder of the frame.
            if (root)
            {
                root.SetActive(false);
                UnityEngine.Object.Destroy(root);
            }
            root = null;
            raycaster = null;
        }
    }

    // Standalone root: clicks cannot bubble to another object's UI handlers.
    // It exists only during the panel's lifetime and owns no mesh or material.
    internal sealed class WindowPointerRaycaster : BaseRaycaster
    {
        internal Rect Window,Attached,Toolbar,ToolbarPanel,Floating,FloatingLayers,Reference,QuickColor,CustomSlots,OptionFinder;
        public override Camera eventCamera { get { return null; } }
        public override int sortOrderPriority { get { return int.MaxValue; } }
        public override int renderOrderPriority { get { return int.MaxValue; } }

        public override void Raycast(PointerEventData eventData, List<RaycastResult> resultAppendList)
        {
            if (!isActiveAndEnabled || eventData == null || resultAppendList == null) return;
            var point = new Vector2(eventData.position.x, Screen.height - eventData.position.y);
            if (!Window.Contains(point) && !OptionFinder.Contains(point) && !Attached.Contains(point) && !Toolbar.Contains(point) && !ToolbarPanel.Contains(point) && !Floating.Contains(point) && !FloatingLayers.Contains(point) && !Reference.Contains(point) && !QuickColor.Contains(point) && !CustomSlots.Contains(point)) return;
            resultAppendList.Add(new RaycastResult
            {
                gameObject = gameObject,
                module = this,
                distance = 0,
                index = resultAppendList.Count,
                depth = int.MaxValue,
                sortingOrder = short.MaxValue,
                screenPosition = eventData.position
            });
        }
    }
}
