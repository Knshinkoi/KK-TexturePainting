using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.22). Pen pressure from drawing tablets, read through
    // KKAPI's WinTab reader (TabletManager). It listens only while texture
    // painting is shown and "Use pen pressure" is on. When the pen has not
    // been near the tablet for a moment, or no tablet, WinTab driver or new
    // enough KKAPI is found, every brush stays at full strength.
    internal static class PenPressure
    {
        private const double NearSeconds = .5;
        private static readonly Stopwatch clock = Stopwatch.StartNew();
        private static bool listening, unsupported, saveWanted;
        private static volatile float raw = 1f;
        private static long lastPacketTicks = long.MinValue;
        private static string problem;

        private static ConfigEntry<bool> enabledEntry, sizeEntry, opacityEntry, flowEntry;
        private static ConfigEntry<float> minimumSizeEntry, minimumOpacityEntry, minimumFlowEntry, curveEntry;
        private static ConfigEntry<bool> stabilizeEntry;
        private static ConfigEntry<int> strengthEntry;
        private const float DefaultMinimumSize = .05f;
        internal static bool Enabled = true, Size = true, Opacity, Flow;
        internal static float MinimumSize = DefaultMinimumSize, MinimumOpacity, MinimumFlow, Curve = 1f;
        internal static bool Stabilize;
        internal static int Stabilization = 45;

        internal static void Initialize(ConfigFile config)
        {
            enabledEntry = config.Bind("Pen pressure", "Enabled", true, "Use pen pressure from a drawing tablet (WinTab driver) while texture painting.");
            sizeEntry = config.Bind("Pen pressure", "Size", true, "Pen pressure changes the brush size.");
            opacityEntry = config.Bind("Pen pressure", "Opacity", false, "Pen pressure changes the stroke opacity.");
            flowEntry = config.Bind("Pen pressure", "Flow", false, "Pen pressure changes the flow.");
            minimumSizeEntry = config.Bind("Pen pressure", "MinimumSize", DefaultMinimumSize, "Brush size at the lightest touch, as a fraction of the brush size.");
            minimumOpacityEntry = config.Bind("Pen pressure", "MinimumOpacity", 0f, "Opacity at the lightest touch, as a fraction of the stroke opacity.");
            minimumFlowEntry = config.Bind("Pen pressure", "MinimumFlow", 0f, "Flow at the lightest touch, as a fraction of the flow.");
            curveEntry = config.Bind("Pen pressure", "Curve", 1f, "Pressure curve. Below 1 reacts to light touches; above 1 needs a firmer press.");
            Enabled = enabledEntry.Value; Size = sizeEntry.Value; Opacity = opacityEntry.Value; Flow = flowEntry.Value;
            MinimumSize = Mathf.Clamp01(minimumSizeEntry.Value); MinimumOpacity = Mathf.Clamp01(minimumOpacityEntry.Value);
            MinimumFlow = Mathf.Clamp01(minimumFlowEntry.Value); Curve = Mathf.Clamp(curveEntry.Value, .2f, 4f);
            stabilizeEntry = config.Bind("Stroke behavior", "Stabilizer", false, "Smooth freehand and spray strokes with a mouse or pen.");
            strengthEntry = config.Bind("Stroke behavior", "Stabilization", 45, "How much the brush follows behind the pointer, from 0 to 100.");
            Stabilize = stabilizeEntry.Value;
            Stabilization = Mathf.Clamp(strengthEntry.Value, 0, 100);
            // Migrate only the complete old stock profile, once. Keep the master
            // switch independent, and allow people to choose the old settings again.
            var migrated = config.Bind("Pen pressure", "SizeOnlyDefaultsApplied", false, "The original pressure defaults have already been checked.");
            if (!migrated.Value)
            {
                if (Size && Opacity && !Flow && MinimumSize == .15f && MinimumOpacity == 0f && MinimumFlow == 0f && Curve == 1f)
                {
                    ResetPressure();
                    opacityEntry.Value = Opacity;
                    minimumSizeEntry.Value = MinimumSize;
                }
                migrated.Value = true;
            }
        }

        internal static void ResetPressure()
        {
            Size = true; Opacity = Flow = false;
            MinimumSize = DefaultMinimumSize; MinimumOpacity = MinimumFlow = 0f; Curve = 1f;
            MarkChanged();
        }

        internal static void MarkChanged() { saveWanted = true; }

        // Written once a slider is released, not on every drag step.
        internal static void SaveWhenIdle()
        {
            if (!saveWanted || GUIUtility.hotControl != 0 || enabledEntry == null) return;
            saveWanted = false;
            if (enabledEntry.Value != Enabled) enabledEntry.Value = Enabled;
            if (sizeEntry.Value != Size) sizeEntry.Value = Size;
            if (opacityEntry.Value != Opacity) opacityEntry.Value = Opacity;
            if (flowEntry.Value != Flow) flowEntry.Value = Flow;
            if (minimumSizeEntry.Value != MinimumSize) minimumSizeEntry.Value = MinimumSize;
            if (minimumOpacityEntry.Value != MinimumOpacity) minimumOpacityEntry.Value = MinimumOpacity;
            if (minimumFlowEntry.Value != MinimumFlow) minimumFlowEntry.Value = MinimumFlow;
            if (curveEntry.Value != Curve) curveEntry.Value = Curve;
            if (stabilizeEntry.Value != Stabilize) stabilizeEntry.Value = Stabilize;
            if (strengthEntry.Value != Stabilization) strengthEntry.Value = Stabilization;
        }

        internal static void SetListening(bool on)
        {
            on = on && Enabled;
            if (on == listening || (on && unsupported)) return;
            try
            {
                if (on) KkapiTablet.Subscribe(); else KkapiTablet.Unsubscribe();
                listening = on;
            }
            catch (Exception ex)
            {
                listening = false; unsupported = true;
                problem = "Pen pressure is unavailable with this game setup (" + ex.GetType().Name + "). Update the Modding API (KKAPI) to use a drawing tablet.";
            }
            if (!listening) { raw = 1f; lastPacketTicks = long.MinValue; }
        }

        internal static void Receive(float pressure)
        {
            raw = float.IsNaN(pressure) ? 1f : Mathf.Clamp01(pressure);
            lastPacketTicks = clock.ElapsedTicks;
        }

        private static bool TabletFound
        {
            get
            {
                if (!listening) return false;
                try { return KkapiTablet.Available; }
                catch (Exception) { return false; }
            }
        }

        // The pen sent data recently: hovering or touching the tablet.
        internal static bool PenNear
        {
            get
            {
                long last = lastPacketTicks;
                return listening && last != long.MinValue && (clock.ElapsedTicks - last) < (long)(NearSeconds * Stopwatch.Frequency);
            }
        }

        // Raw pressure 0..1 for painting; full strength for the mouse.
        internal static float Current { get { return PenNear ? raw : 1f; } }

        internal static float Shaped(float pressure) { return Mathf.Pow(Mathf.Clamp01(pressure), Mathf.Clamp(Curve, .2f, 4f)); }
        internal static float SizeScale(float pressure) { return Size && pressure < 1f ? Mathf.Lerp(MinimumSize, 1f, Shaped(pressure)) : 1f; }
        internal static float OpacityScale(float pressure) { return Opacity && pressure < 1f ? Mathf.Lerp(MinimumOpacity, 1f, Shaped(pressure)) : 1f; }
        internal static float FlowScale(float pressure) { return Flow && pressure < 1f ? Mathf.Lerp(MinimumFlow, 1f, Shaped(pressure)) : 1f; }

        internal static string Status
        {
            get
            {
                if (!Enabled) return "Pen pressure is off. Strokes use the full brush settings.";
                if (unsupported) return problem;
                if (!TabletFound) return "No drawing tablet found. Painting works as with a mouse. A tablet needs its WinTab driver; on some drivers turn on WinTab (or Windows Ink) in the tablet settings.";
                return PenNear ? "Tablet connected · pen pressure " + Mathf.RoundToInt(raw * 100) + "%" : "Tablet connected · move the pen over the tablet. The mouse paints at full strength.";
            }
        }

        // All KKAPI tablet types stay in this class. With an older KKAPI they
        // fail when first used, and the caller turns pen pressure off.
        private static class KkapiTablet
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            internal static void Subscribe() { KKAPI.Utilities.TabletManager.Subscribe(OnPackets); }
            [MethodImpl(MethodImplOptions.NoInlining)]
            internal static void Unsubscribe() { KKAPI.Utilities.TabletManager.Unsubscribe(OnPackets); }
            internal static bool Available { [MethodImpl(MethodImplOptions.NoInlining)] get { return KKAPI.Utilities.TabletManager.IsAvailable; } }

            private static void OnPackets(KKAPI.Packet[] packets)
            {
                if (packets == null || packets.Length == 0) return;
                float maximum = (float)KKAPI.Utilities.TabletManager.MaxPressure;
                if (maximum <= 0f) return;
                Receive(packets[packets.Length - 1].NormalPressure / maximum);
            }
        }
    }
}
