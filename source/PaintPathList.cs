using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.284): the Path tool's list of paths (user request: "an arbitrary number of paths, and
    // switch between them on the fly", as in Blender). Kept free of panel state so it can be checked outside
    // the game. One path is the chosen one: it is the live path every path feature works on. The others wait
    // in the list as copies.

    // Where a path's points belong: a material of a mesh. Key names it in the project file; Piece and Slot
    // are the live ones. A point can move to another surface of the same mesh, for example after another
    // texture is shown or the project is opened again.
    internal sealed class PaintPathHome
    {
        internal string Key, Label;
        internal Renderer Piece;
        internal int Slot;

        internal bool SamePlace(PaintPathHome other)
        {
            return other != null && !ReferenceEquals(Piece, null) && ReferenceEquals(Piece, other.Piece) && Slot == other.Slot;
        }
    }

    // A mesh material that can be painted now.
    internal sealed class PaintPathGround
    {
        internal TexturePaintSurface Surface; // null for paths drawn in the 2D view
        internal PaintPathHome Home;
        internal readonly List<string> Keys = new List<string>();

        internal bool Holds(PaintPathHome home)
        {
            return home != null && (home.SamePlace(Home) || (home.Key != null && Keys.Contains(home.Key)));
        }
    }

    internal static class PaintPathBinding
    {
        // The same shape on the surfaces in use now. Returns 'shape' itself when nothing had to change, and
        // null when a point's mesh is not there (or its faces changed).
        internal static PaintPath.State Bind(PaintPath.State shape, List<PaintPathGround> grounds)
        {
            bool changed = false;
            var result = new PaintPath.State { Closed = shape.Closed };
            foreach (var point in shape.Points)
            {
                var next = Bind(point, grounds);
                if (next == null) return null;
                changed |= !ReferenceEquals(next, point);
                result.Points.Add(next);
            }
            foreach (var bends in shape.Bends)
            {
                var list = new List<PaintPathPoint>(bends.Count);
                foreach (var bend in bends)
                {
                    var next = Bind(bend, grounds);
                    if (next == null) return null;
                    changed |= !ReferenceEquals(next, bend);
                    list.Add(next);
                }
                result.Bends.Add(list);
            }
            return changed ? result : shape;
        }

        // By Claude (0.50.285): every material the path has points on, each once.
        internal static List<PaintPathHome> Homes(PaintPath.State shape)
        {
            var homes = new List<PaintPathHome>();
            foreach (var point in shape.Points) AddHome(homes, point.Home);
            foreach (var bends in shape.Bends) foreach (var bend in bends) AddHome(homes, bend.Home);
            return homes;
        }

        private static void AddHome(List<PaintPathHome> homes, PaintPathHome home)
        {
            if (home == null) return;
            foreach (var known in homes)
                if (ReferenceEquals(known, home) || known.SamePlace(home) || (known.Key != null && known.Key == home.Key)) return;
            homes.Add(home);
        }

        // At least part of the path is on a material that is painted now. A path without points is at home anywhere.
        internal static bool Near(PaintPath.State shape, List<PaintPathGround> painted)
        {
            if (shape.Points.Count == 0) return true;
            foreach (var home in Homes(shape)) foreach (var ground in painted) if (ground.Holds(home)) return true;
            return false;
        }

        private static PaintPathPoint Bind(PaintPathPoint point, List<PaintPathGround> grounds)
        {
            foreach (var ground in grounds)
                if (point.Flat ? ground.Home.SamePlace(point.Home) : ReferenceEquals(ground.Surface, point.Surface) && point.Valid) return point;
            foreach (var ground in grounds)
            {
                if (!ground.Holds(point.Home)) continue;
                var moved = point.On(ground);
                if (moved != null) return moved;
            }
            return null;
        }
    }

    internal sealed class PaintPathEntry
    {
        internal string Name = "";
        internal bool Smooth;
        internal PaintPath.State Shape = new PaintPath.State(); // out of date for the chosen path while it is edited
        internal int Used;                                      // the highest one was chosen last
        internal bool Here = true;                              // its mesh can be painted now
        internal bool Near = true;                              // at least part of it is on a material painted now

        internal bool Flat { get { return Shape.Points.Count > 0 && Shape.Points[0].Flat; } }
        internal string MeshLabel
        {
            get
            {
                var names = new List<string>();
                foreach (var home in PaintPathBinding.Homes(Shape))
                    if (!string.IsNullOrEmpty(home.Label) && !names.Contains(home.Label)) names.Add(home.Label);
                return names.Count == 0 ? "another material" : names.Count < 3 ? string.Join(" and ", names.ToArray()) : names[0] + " and " + (names.Count - 1) + " other materials";
            }
        }

        // The faint line of a path that is not chosen; rebuilt when its shape or the cloth under it moved.
        private PaintPath drawn;
        private PaintPath.State drawnShape;
        internal readonly List<Vector3> Line = new List<Vector3>(), Outward = new List<Vector3>(), LineKey = new List<Vector3>();
        internal readonly List<bool> Break = new List<bool>();
        internal PaintPath Drawn
        {
            get
            {
                if (drawn == null) drawn = new PaintPath();
                if (!ReferenceEquals(drawnShape, Shape)) { drawn.Restore(Shape); drawnShape = Shape; }
                return drawn;
            }
        }
    }

    internal sealed class PaintPathList
    {
        internal const int MaxPaths = 256, MaxPoints = 4096, NameLength = 40;
        internal readonly PaintPath Live;
        internal readonly List<PaintPathEntry> Entries = new List<PaintPathEntry>();
        internal PaintPathEntry Chosen { get; private set; }
        // The chosen path's mesh went away: the last used path that fits is chosen again when it can be.
        internal bool Parked { get; private set; }
        internal bool Dirty;
        private int uses;

        internal PaintPathList(PaintPath live) { Live = live; }

        // Undo keeps the whole list, so deleted, new and copied paths come back too. Shapes are shared
        // between steps; they are replaced, never changed.
        internal sealed class State
        {
            internal readonly List<PaintPathEntry> Entries = new List<PaintPathEntry>();
            internal readonly List<PaintPath.State> Shapes = new List<PaintPath.State>();
            internal PaintPathEntry Chosen;
        }

        internal State Save()
        {
            Keep();
            var state = new State { Chosen = Chosen };
            foreach (var entry in Entries) { state.Entries.Add(entry); state.Shapes.Add(entry.Shape); }
            return state;
        }

        internal void Restore(State state)
        {
            Entries.Clear(); Entries.AddRange(state.Entries);
            for (int i = 0; i < Entries.Count; i++) Entries[i].Shape = state.Shapes[i];
            Chosen = state.Chosen;
            if (Chosen == null) Live.Clear(); else { Live.Restore(Chosen.Shape); Chosen.Used = ++uses; }
            Parked = false; Dirty = true;
        }

        // The chosen path's shape goes into the list.
        internal void Keep() { if (Chosen != null) Chosen.Shape = Live.Save(); }

        internal void Clear() { Entries.Clear(); Chosen = null; Live.Clear(); Parked = Dirty = false; uses = 0; }

        internal void Load(List<PaintPathEntry> entries, int chosen)
        {
            Clear();
            Entries.AddRange(entries);
            if (chosen >= 0 && chosen < Entries.Count) Entries[chosen].Used = uses = 1;
            Parked = Entries.Count > 0;
        }

        internal void Choose(PaintPathEntry entry)
        {
            if (entry == Chosen) return;
            Keep();
            Chosen = entry; entry.Used = ++uses; Parked = false;
            Live.Restore(entry.Shape);
        }

        internal PaintPathEntry New(bool smooth)
        {
            CheckRoom();
            var entry = new PaintPathEntry { Name = FreeName(null), Smooth = smooth };
            Entries.Add(entry); Choose(entry); Dirty = true;
            return entry;
        }

        internal PaintPathEntry Duplicate()
        {
            if (Chosen == null) return null;
            CheckRoom(); Keep();
            var entry = new PaintPathEntry { Name = FreeName(Chosen.Name), Smooth = Chosen.Smooth, Shape = Chosen.Shape };
            Entries.Insert(Entries.IndexOf(Chosen) + 1, entry); Choose(entry); Dirty = true;
            return entry;
        }

        internal void CheckRoom()
        {
            if (Entries.Count >= MaxPaths) throw new InvalidOperationException("This project has " + MaxPaths + " paths, which is the limit. Delete one you no longer need first.");
        }

        internal void Delete(PaintPathEntry entry)
        {
            if (entry == Chosen) { Keep(); Chosen = null; Live.Clear(); Parked = false; }
            if (Entries.Remove(entry)) Dirty = true;
        }

        internal void Park()
        {
            if (Chosen == null) return;
            Keep(); Chosen.Here = false; Chosen = null; Live.Clear(); Parked = true;
        }

        // "Path 4", or "Hem 2" for a copy of "Hem".
        internal string FreeName(string of)
        {
            string stem = "Path"; int number = 1;
            if (!string.IsNullOrEmpty(of))
            {
                int end = of.Length;
                while (end > 0 && of[end - 1] >= '0' && of[end - 1] <= '9') end--;
                bool numbered = end > 1 && end < of.Length && of.Length - end < 6 && of[end - 1] == ' ';
                stem = numbered ? of.Substring(0, end - 1) : of; number = 2;
                if (stem.Length > NameLength - 6) stem = stem.Substring(0, NameLength - 6).TrimEnd();
            }
            while (Entries.Exists(e => string.Equals(e.Name, stem + " " + number, StringComparison.OrdinalIgnoreCase))) number++;
            return stem + " " + number;
        }
    }
}
