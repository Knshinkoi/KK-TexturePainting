using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.284): the list of paths in the Path tool: choose, add, copy, rename and delete paths,
    // show the others as faint lines, and keep them with the project. A path stays in the list when its mesh
    // is not painted now; it can be used again when that mesh is.
    // By Claude (0.50.285): paths on other materials are left out of the list (a checkbox), and clicking a greyed
    // path opens its material (user requests).
    internal sealed partial class TexturePaintingPanel
    {
        private PaintPathList pathListStore;
        private PaintPathList Paths { get { return pathListStore ?? (pathListStore = new PaintPathList(paintPath)); } }
        private bool pathShowOthers = true, pathsUnreadable;
        private float nextPathFits, nextPathReturn;

        private struct PathRow { internal PaintPathEntry Entry; internal string Text, Hint; internal bool Here, On; }
        // Kept from one layout pass to the next, because IMGUI needs the same controls until then.
        private readonly List<PathRow> pathRows = new List<PathRow>();
        private PaintPathEntry pathNamed;
        private int pathsHidden;
        private bool pathTogglesFit;
        private const string pathShowLabel = "Show other paths faintly";
        private string pathHideLabel = "";

        // ---- which mesh a path belongs to ----

        private PaintPathGround PathGroundOf(TexturePaintSurface on, Renderer piece, int index)
        {
            var ground = new PaintPathGround { Surface = on, Home = new PaintPathHome { Piece = piece, Slot = index } };
            foreach (var record in namedTextures.Values)
            {
                if (record.Edit.Renderer != piece || record.Edit.Slot != index) continue;
                string key = SelectionSlotTarget(record.Edit.Document, on, piece, index, null).TargetKey;
                if (!string.IsNullOrEmpty(key) && !ground.Keys.Contains(key)) ground.Keys.Add(key);
                if (string.IsNullOrEmpty(ground.Home.Label))
                    ground.Home.Label = (string.IsNullOrEmpty(record.Info.Garment) ? record.Info.Mesh : record.Info.Garment) +
                        (string.IsNullOrEmpty(record.Info.Material) ? "" : " → " + record.Info.Material); // By Claude (0.50.285): the material too
            }
            if (ground.Keys.Count > 0) ground.Home.Key = ground.Keys[0];
            if (string.IsNullOrEmpty(ground.Home.Label) && piece) ground.Home.Label = piece.name;
            return ground;
        }

        private List<PaintPathGround> PathGrounds(bool flat)
        {
            var list = new List<PaintPathGround>();
            if (PathGroundWaiting(flat)) return list;
            if (flat) list.Add(PathGroundOf(null, target, slot));
            else if (!PaintAcrossCheckedMeshes) list.Add(PathGroundOf(surface, target, slot));
            else foreach (var item in multiTargets)
                if (item.Surface != null && item.Surface.Positions != null) list.Add(PathGroundOf(item.Surface, item.Renderer, item.Slot));
            return list;
        }

        // By Claude (0.50.285): every material painted now: the one shown, or all checked ones.
        private List<PaintPathGround> PaintedPathGrounds()
        {
            var list = new List<PaintPathGround>();
            if (MultiMeshPainting) { foreach (var item in multiTargets) list.Add(PathGroundOf(item.Surface, item.Renderer, item.Slot)); }
            else if (target) list.Add(PathGroundOf(surface, target, slot));
            return list;
        }

        // Nothing to compare with yet, for example while another texture opens.
        private bool PathGroundWaiting(bool flat)
        {
            if (flat) return document == null || !target;
            return PaintAcrossCheckedMeshes ? multiTargets.Count == 0 : !target || surface == null || surface.Positions == null;
        }

        // 'on' is null for the 2D view.
        private PaintPathHome PathHomeOf(TexturePaintSurface on)
        {
            if (paintPath.Points.Count > 0)
            {
                var last = paintPath.Points[paintPath.Points.Count - 1];
                if (last.Surface == on && last.Home != null) return last.Home;
            }
            if (on != null && PaintAcrossCheckedMeshes)
                foreach (var item in multiTargets) if (item.Surface == on) return PathGroundOf(on, item.Renderer, item.Slot).Home;
            return PathGroundOf(on, target, slot).Home;
        }

        private PaintPathPoint PathPointOn(TexturePaintSurface on, TexturePaintSurface.Hit hit)
        {
            var point = PaintPathPoint.FromHit(on, hit);
            if (point != null) point.Home = PathHomeOf(on);
            return point;
        }

        private PaintPathPoint PathPointAt(Vector2 uv)
        {
            var point = PaintPathPoint.FromUv(uv);
            point.Home = PathHomeOf(null);
            return point;
        }

        private bool PathStandsHere()
        {
            if (paintPath.Flat)
            {
                if (document == null || !target) return false;
                foreach (var point in paintPath.Points) if (point.Home == null || point.Home.Piece != target || point.Home.Slot != slot) return false;
                return true;
            }
            TexturePaintSurface last = null;
            for (int i = 0; i < paintPath.Points.Count; i++)
            {
                if (!PathPointStandsHere(paintPath.Points[i], ref last)) return false;
                foreach (var bend in paintPath.Segments[i].Bends) if (!PathPointStandsHere(bend, ref last)) return false;
            }
            return true;
        }

        private bool PathPointStandsHere(PaintPathPoint point, ref TexturePaintSurface last)
        {
            if (!point.Valid) return false;
            if (point.Surface == last) return true;
            last = point.Surface;
            if (!PaintAcrossCheckedMeshes) return last == surface;
            foreach (var t in multiTargets) if (t.Surface == last) return true;
            return false;
        }

        // True when the chosen path is ready to use (or there is none). A path whose mesh is no longer painted
        // waits in the list.
        private bool ValidatePath()
        {
            if (paintPath.Points.Count == 0)
            {
                if (Paths.Parked) ReturnToPath();
                if (paintPath.Points.Count == 0) return true;
            }
            if (PathStandsHere()) return true;
            bool flat = paintPath.Flat;
            if (PathGroundWaiting(flat)) return false;
            var shape = paintPath.Save();
            var bound = PaintPathBinding.Bind(shape, PathGrounds(flat));
            if (bound != null)
            {
                if (!ReferenceEquals(bound, shape)) paintPath.Restore(bound);
                if (!PaintAcrossCheckedMeshes) ClearPathHistory(); // the Undo steps of another texture are not mixed with these
                return true;
            }
            string name = Paths.Chosen == null ? "The path" : "“" + Paths.Chosen.Name + "”"; // By Claude (0.50.285): it may leave the list
            Paths.Park(); paintPath.Clear();
            pathDragOnCanvas = false; EndPathDrag(); ClearPathHistory(); nextPathFits = nextPathReturn = 0;
            if (tool == PathTool) Message(name + " belongs to another material. It is kept, and is back when you paint that material again.");
            return false;
        }

        // The path used last among those that fit the mesh painted now.
        private void ReturnToPath()
        {
            if (Time.realtimeSinceStartup < nextPathReturn) return;
            nextPathReturn = Time.realtimeSinceStartup + .25f;
            nextPathFits = 0; RefreshPathFits();
            PaintPathEntry best = null;
            foreach (var entry in Paths.Entries)
                if (entry.Here && entry.Shape.Points.Count > 0 && (best == null || entry.Used > best.Used)) best = entry;
            if (best == null) return;
            Paths.Choose(best); pathSmooth = best.Smooth;
        }

        // Which waiting paths can be used now; also moves them onto the surfaces in use.
        private void RefreshPathFits()
        {
            if (Time.realtimeSinceStartup < nextPathFits) return;
            nextPathFits = Time.realtimeSinceStartup + .3f;
            List<PaintPathGround> model = null, texture = null, painted = null;
            foreach (var entry in Paths.Entries)
            {
                if (entry == Paths.Chosen || entry.Shape.Points.Count == 0) { entry.Here = entry.Near = true; continue; }
                if (entry.Flat && texture == null) texture = PathGrounds(true);
                if (!entry.Flat && model == null) model = PathGrounds(false);
                var bound = PaintPathBinding.Bind(entry.Shape, entry.Flat ? texture : model);
                entry.Here = bound != null;
                if (bound != null) entry.Shape = bound;
                if (painted == null) painted = PaintedPathGrounds();
                entry.Near = entry.Here || PaintPathBinding.Near(entry.Shape, painted);
            }
        }

        // ---- the actions ----

        private bool RoomForPath(bool needed)
        {
            if (!needed || Paths.Entries.Count < PaintPathList.MaxPaths) return true;
            Message("This project has " + PaintPathList.MaxPaths + " paths, which is the limit. Delete one you no longer need first."); return false;
        }

        // Before a path gets its first point.
        private void EnsurePathEntry() { if (Paths.Chosen == null) Paths.New(pathSmooth); }

        // A click on the model while a 2D path is chosen, or the other way round: a new path; the old one is kept.
        private void StartPathElsewhere(string place)
        {
            string old = Paths.Chosen == null ? null : Paths.Chosen.Name;
            string name = Paths.New(pathSmooth).Name;
            Message("Started “" + name + "” " + place + (old == null ? "." : ". “" + old + "” stays in the Paths list."));
        }

        private bool PathListBusy()
        {
            if (!Busy && !gesture && !finishStroke && pathDragKind == 0 && !multiHistory.IsOpen) return false;
            Message("Let the current stroke finish before changing the paths."); return true;
        }

        private void ChoosePath(PaintPathEntry entry)
        {
            GUIUtility.keyboardControl = 0; // the name box must not write the old name into this path
            if (entry == Paths.Chosen || PathListBusy()) return;
            nextPathFits = 0; RefreshPathFits();
            if (!entry.Here) { GoToPath(entry); return; } // By Claude (0.50.285)
            Paths.Choose(entry); pathSmooth = entry.Smooth;
        }

        // ---- By Claude (0.50.285): opening the material of a path ----

        private sealed class PathPlace { internal Renderer Piece; internal int Slot; internal string Label; }
        private PaintPathEntry pathWanted; // chosen as soon as its material is open (a question may have to be answered first)
        private string pathWantedNote;

        // Opens what the path needs and chooses it. Everything is checked first, so a path that can't be used changes nothing.
        private void GoToPath(PaintPathEntry entry)
        {
            string name = "“" + entry.Name + "”";
            if (ChangingCheckedTargetsBlocked || HasPendingConfirmation || BakeDecisionPending || UvEditing) { Message("Finish what you're doing now, then click " + name + " again."); return; }
            var places = new List<PathPlace>();
            foreach (var home in PaintPathBinding.Homes(entry.Shape))
            {
                string label = string.IsNullOrEmpty(home.Label) ? "another material" : home.Label;
                var place = FindPathPlace(home);
                if (place == null) { Message(name + " is on " + label + ", which isn't equipped now (or its mesh changed). Equip it to use this path."); return; }
                if (!RendererVisibleWithoutEditingFocus(place.Piece)) { Message(name + " is on " + label + ", which is hidden. Show it, then click the path again."); return; }
                place.Label = label;
                places.Add(place);
            }
            if (places.Count == 0) return;
            if (!MultiMeshPainting && places.Count > 1)
            {
                Message(name + " runs across " + entry.MeshLabel + ". Turn on Paint across multiple meshes to use it.");
                return;
            }
            var missing = new List<PathPlace>();
            foreach (var place in places)
            {
                string problem = null;
                if (!MultiMeshPainting) { if (!PathModeFits(place)) problem = "This material has no " + Modes[mode] + " texture. Open another texture type first."; }
                else if (!MultiTargetSelected(place.Piece, place.Slot)) { problem = MultiTargetProblem(place.Piece, place.Slot); missing.Add(place); }
                if (problem != null) { Message(name + " is on " + place.Label + ". " + problem); return; }
            }
            pathWanted = entry;
            pathWantedNote = missing.Count == 0 ? "Opened " + places[0].Label + " and chose " + name + "." :
                "Checked " + missing[0].Label + (missing.Count == 1 ? "" : " and " + (missing.Count == 2 ? missing[1].Label : missing.Count - 1 + " other materials")) + ", and chose " + name + ".";
            Attempt(delegate
            {
                foreach (var place in missing) if (!MultiTargetSelected(place.Piece, place.Slot)) SetMultiTarget(place.Piece, place.Slot, true);
                nextPathFits = 0; RefreshPathFits();
                if (!entry.Here && !HasPendingConfirmation) OpenPathPlace(places[0]);
            });
            ChooseWantedPath();
        }

        private bool PathModeFits(PathPlace place)
        {
            if (mode == OverlayMode) return SkinPart(place.Piece, place.Slot) != 0;
            return SupportsPaintMode(MultiOriginalMaterial(place.Piece, place.Slot), place.Piece, place.Slot, mode);
        }

        // The same steps as choosing the material in Painting targets; the texture type stays the same.
        private void OpenPathPlace(PathPlace place)
        {
            if (MultiMeshPainting) { ChangeViewedTexture(place.Piece, place.Slot, multiMode); return; }
            var item = WorkItemFor(place.Piece);
            if (item != null) RememberWorkView(item, place.Piece, place.Slot);
            // "Hide everything else" moves to the garment that opens.
            FollowSkinIsolationBrowser(item);
            FollowAccessoryVisibilityBrowser(item == null ? null : item.AccessoryRoot);
            FollowGarmentVisibilityBrowser(item == null ? -1 : item.Slot, item == null || item.Slot < 0 ? null : place.Piece);
            ChangeViewedTexture(place.Piece, place.Slot, mode);
        }

        // Also runs each layout pass while a path waits for an answer to a question.
        private void ChooseWantedPath()
        {
            if (pathWanted == null) return;
            var entry = pathWanted;
            if (Paths.Entries.Contains(entry) && !Busy && !gesture)
            {
                nextPathFits = 0; RefreshPathFits();
                if (entry.Here && entry != Paths.Chosen)
                {
                    pathWanted = null;
                    Paths.Choose(entry); pathSmooth = entry.Smooth;
                    if (!PaintAcrossCheckedMeshes) ClearPathHistory(); // the Undo steps of another texture are not mixed with these
                    Message(pathWantedNote);
                    return;
                }
            }
            if (!HasPendingConfirmation) pathWanted = null; // answered with No, or the material could not be opened
        }

        // Where a path's material is now. Null when it isn't equipped, or its mesh is another one.
        private PathPlace FindPathPlace(PaintPathHome home)
        {
            if (home.Piece && OwnsPaintTransform(home.Piece.transform) && MultiOriginalMaterial(home.Piece, home.Slot)) return new PathPlace { Piece = home.Piece, Slot = home.Slot };
            if (home.Key == null) return null;
            foreach (var record in namedTextures.Values)
            {
                var piece = record.Edit.Renderer;
                if (!piece || !OwnsPaintTransform(piece.transform)) continue;
                if (SelectionSlotTarget(record.Edit.Document, null, piece, record.Edit.Slot, null).TargetKey == home.Key) return new PathPlace { Piece = piece, Slot = record.Edit.Slot };
            }
            // Not opened since the project was: compare every equipped mesh with that material slot.
            foreach (var known in targets)
            {
                if (!known.Renderer || home.Slot < 0 || home.Slot >= known.MaterialCount) continue;
                try
                {
                    var material = MultiOriginalMaterial(known.Renderer, home.Slot);
                    if (!material) continue;
                    if (SelectionBindingKeyOf(DescribeProjectTarget(known.Renderer, home.Slot, material, "_MainTex", "Main texture")) == home.Key)
                        return new PathPlace { Piece = known.Renderer, Slot = home.Slot };
                }
                catch (InvalidOperationException) { } // a mesh without a catalog entry or readable layout can't be the one
                catch (UnityException) { }
            }
            return null;
        }

        private void AddPath()
        {
            GUIUtility.keyboardControl = 0;
            if (PathListBusy()) return;
            if (Paths.Chosen != null && paintPath.Points.Count == 0) { Message("“" + Paths.Chosen.Name + "” has no points yet. Click the model or the 2D view to draw it."); return; }
            Attempt(delegate
            {
                Paths.CheckRoom(); RecordPathEdit();
                Message("“" + Paths.New(pathSmooth).Name + "” is ready. Click the model or the 2D view to draw it.");
            });
        }

        private void DuplicatePath()
        {
            GUIUtility.keyboardControl = 0;
            if (Paths.Chosen == null || PathListBusy()) return;
            Attempt(delegate
            {
                Paths.CheckRoom(); RecordPathEdit();
                Message("“" + Paths.Duplicate().Name + "” is a copy on the same spot. Drag its points to move it.");
            });
        }

        private void DeletePath(PaintPathEntry entry)
        {
            GUIUtility.keyboardControl = 0;
            if (PathListBusy()) return;
            RecordPathEdit(); Paths.Delete(entry);
            Message("Deleted “" + entry.Name + "”. " + PaintUndoShortcut.Label + " brings it back.");
        }

        private void SetPathSmooth(bool smooth)
        {
            if (smooth == pathSmooth) return;
            pathSmooth = smooth;
            if (Paths.Chosen != null) { Paths.Chosen.Smooth = smooth; Paths.Dirty = true; }
        }

        // ---- the list in the Path panel ----

        private static string PathCount(int points, bool closed)
        {
            return points == 0 ? "no points yet" : points + (points == 1 ? " point" : " points") + (closed ? ", closed" : "");
        }

        private void RefreshPathRows()
        {
            ChooseWantedPath(); // By Claude (0.50.285)
            ValidatePath(); RefreshPathFits();
            pathRows.Clear(); pathNamed = Paths.Chosen; pathsHidden = 0;
            bool hide = PathListPreferences.HideOthers;
            foreach (var entry in Paths.Entries)
            {
                bool on = entry == Paths.Chosen, flat = on ? paintPath.Flat : entry.Flat;
                if (hide && !on && !entry.Near) { pathsHidden++; continue; } // By Claude (0.50.285)
                string text = (string.IsNullOrEmpty(entry.Name) ? "(no name)" : entry.Name) + "   ·   " +
                    (on ? PathCount(paintPath.Points.Count, paintPath.Closed) : PathCount(entry.Shape.Points.Count, entry.Shape.Closed)) + (flat ? ", 2D view" : "");
                string hint = on ? "This path is chosen. Click the model or the 2D view to add points to it." : "Choose this path to edit it, paint along it or select inside it.";
                if (!entry.Here)
                {
                    text += ", on " + entry.MeshLabel;
                    hint = MultiMeshPainting ? "Check " + entry.MeshLabel + " and choose this path. Your other checks are kept." : "Open " + entry.MeshLabel + " and choose this path."; // By Claude (0.50.285)
                }
                pathRows.Add(new PathRow { Entry = entry, Text = text, Hint = hint, Here = entry.Here, On = on });
            }
            // By Claude (0.50.285): both checkboxes share a row when they fit.
            pathHideLabel = "Hide paths on materials you're not painting" + (pathsHidden == 0 ? "" : " (" + pathsHidden + " hidden)");
            pathTogglesFit = GUI.skin.toggle.CalcSize(new GUIContent(pathShowLabel)).x + GUI.skin.toggle.CalcSize(new GUIContent(pathHideLabel)).x + 24f < workChooserWidth - 60f;
        }

        internal static string PathListHeader(bool open, int listed, string chosen)
        {
            return (open ? "▼  " : "▶  ") + "Paths" + " (" + listed + ")" + (open || chosen == null ? "" : ": " + (chosen.Length == 0 ? "(no name)" : chosen));
        }

        private void DrawPathList(UiTheme theme)
        {
            theme.PrepareSlotStyles(); theme.PreparePathStyles();
            if (Event.current.type == EventType.Layout) RefreshPathRows();
            // By Claude (0.50.289): the box folds to this line (user request; wording agreed with the user).
            if (GUILayout.Button(new GUIContent(PathListHeader(PathListPreferences.Open, pathRows.Count, pathNamed == null ? null : pathNamed.Name),
                "Show or hide the list of paths. Click a path in the list to use it. The chosen path keeps working while the list is closed.")))
            {
                PathListPreferences.Open = !PathListPreferences.Open;
                GUIUtility.keyboardControl = 0; // a name box that closes must not keep the shortcuts waiting
            }
            if (!PathListPreferences.Open) return;
            GUILayout.BeginVertical(theme.SlotBar);
            if (pathRows.Count == 0) GUILayout.Label((pathsHidden == 0 ? "Paths: none yet." : "Paths: none on this material yet.") + " Click the model or the 2D view to start one.", theme.MeshDetail);
            for (int i = 0; i < pathRows.Count; i++)
            {
                var row = pathRows[i];
                GUILayout.BeginHorizontal();
                if (GUILayout.Button(new GUIContent(row.Text, row.Hint), row.On ? theme.PathRowOn : row.Here ? theme.PathRow : theme.PathRowOff,
                    GUILayout.MinWidth(60), GUILayout.Height(26))) ChoosePath(row.Entry);
                if (GUILayout.Button(new GUIContent(theme.SlotTrash, "Delete this path. Paint and selections already made are kept. " + PaintUndoShortcut.Label + " brings the path back."),
                    theme.DangerWrappedButton, GUILayout.Width(32), GUILayout.Height(26))) DeletePath(row.Entry);
                GUILayout.EndHorizontal();
            }
            if (pathNamed != null)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(new GUIContent("Path name", "The chosen path's name. Click it to change it."), theme.MeshDetail, GUILayout.ExpandWidth(false));
                string name = GUILayout.TextField(pathNamed.Name ?? "", PaintPathList.NameLength, GUILayout.MinWidth(90));
                if (name != pathNamed.Name) { pathNamed.Name = name; Paths.Dirty = true; }
                GUILayout.EndHorizontal();
            }
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent("New path", "Start another path. The others stay in the list, so you can go back to them at any time. Save project keeps them for next time."),
                theme.WrappedButton)) AddPath();
            bool before = GUI.enabled;
            GUI.enabled = before && pathNamed != null && paintPath.Points.Count > 0;
            if (GUILayout.Button(new GUIContent("Duplicate path", "Make a copy of the chosen path on the same spot and choose the copy."), theme.WrappedButton)) DuplicatePath();
            GUI.enabled = before;
            GUILayout.EndHorizontal();
            bool oneRow = pathTogglesFit;
            if (oneRow) GUILayout.BeginHorizontal();
            pathShowOthers = GUILayout.Toggle(pathShowOthers, new GUIContent("Show other paths faintly",
                "Show the paths that aren't chosen as thin, see-through lines, so you can line a new path up with them. Display only."));
            if (oneRow) GUILayout.Space(16);
            PathListPreferences.HideOthers = GUILayout.Toggle(PathListPreferences.HideOthers, new GUIContent(pathHideLabel,
                "List only the paths on the material you're painting, or on the checked materials. The others are kept. Turn this off to see every path; click a greyed one to open its material."));
            if (oneRow) { GUILayout.FlexibleSpace(); GUILayout.EndHorizontal(); }
            GUILayout.EndVertical();
        }

        // ---- the other paths, as faint lines ----

        private static readonly Color FaintPathOutline = new Color(.03f, .04f, .06f, .35f);
        private Color FaintPathColor() { LoadPathColors(); Color c = pathLineColor; c.a = .5f; return c; }

        private void DrawOtherPaths(Camera camera)
        {
            if (!pathShowOthers || Paths.Entries.Count == 0) return;
            RefreshPathFits();
            Vector3 eye = camera.transform.position;
            Color color = FaintPathColor();
            // At most one line is made again per frame; they take turns while the cloth moves.
            for (int n = 0; n < Paths.Entries.Count; n++)
            {
                int index = (otherPathNext + n) % Paths.Entries.Count;
                if (!ShownOnModel(Paths.Entries[index]) || !BuildOtherPath(Paths.Entries[index])) continue;
                otherPathNext = index + 1; break;
            }
            bool alpha = rawLineKeepsAlpha;
            try
            {
                rawLineKeepsAlpha = true;
                foreach (var entry in Paths.Entries)
                {
                    if (!ShownOnModel(entry)) continue;
                    for (int i = 1; i < entry.Line.Count; i++)
                    {
                        if (entry.Break[i] || Vector3.Dot(entry.Outward[i], eye - entry.Line[i]) <= 0) continue;
                        bool fa, fb; Vector2 a = GuiPoint(camera, entry.Line[i - 1], out fa), b = GuiPoint(camera, entry.Line[i], out fb);
                        if (!fa || !fb) continue;
                        Line(a, b, FaintPathOutline, 3f); Line(a, b, color, 1.5f);
                    }
                }
            }
            finally { rawLineKeepsAlpha = alpha; }
        }

        private bool ShownOnModel(PaintPathEntry entry) { return entry != Paths.Chosen && entry.Here && !entry.Flat && entry.Shape.Points.Count > 1; }

        private readonly List<Vector3> otherPathKey = new List<Vector3>();
        private readonly List<PathDab> otherPathDabs = new List<PathDab>();
        private readonly List<PaintPathPoint> otherPathDiamonds = new List<PaintPathPoint>();
        private int otherPathNext;

        // True when the line was made again: its shape changed, or the cloth under it moved.
        private bool BuildOtherPath(PaintPathEntry entry)
        {
            var path = entry.Drawn;
            otherPathKey.Clear(); otherPathKey.Add(new Vector3(entry.Smooth ? 1 : 0, path.Closed ? 1 : 0, path.Points.Count));
            for (int i = 0; i < path.Points.Count; i++)
            {
                if (!path.Points[i].Valid) return false;
                otherPathKey.Add(path.Points[i].World); otherPathKey.Add(path.Points[i].Outward);
                foreach (var bend in path.Segments[i].Bends) { if (!bend.Valid) return false; otherPathKey.Add(bend.World); }
            }
            if (SamePathKey(otherPathKey, entry.LineKey)) return false;
            entry.LineKey.Clear(); entry.LineKey.AddRange(otherPathKey);
            float step = Mathf.Max(PathRoughLength(path) / 120f, 1e-5f);
            BuildPathOnMesh(path, entry.Smooth, step, otherPathDabs, otherPathDiamonds);
            entry.Line.Clear(); entry.Outward.Clear(); entry.Break.Clear();
            for (int i = 0; i < otherPathDabs.Count; i++)
            {
                var hit = otherPathDabs[i].Hit;
                entry.Break.Add(otherPathDabs[i].BreakBefore || (i > 0 && (hit.Point - entry.Line[i - 1]).magnitude > step * 8f));
                entry.Line.Add(hit.Point); entry.Outward.Add(hit.Normal);
            }
            return true;
        }

        // Moves under a hundredth of a millimetre are only rounding.
        internal static bool SamePathKey(List<Vector3> a, List<Vector3> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++) if ((a[i] - b[i]).sqrMagnitude > 1e-10f) return false;
            return true;
        }

        private readonly List<Vector3> otherFlatLine = new List<Vector3>();

        private void DrawOtherFlatPaths(Rect visible, Rect image, float aspect)
        {
            if (!pathShowOthers || Paths.Entries.Count == 0) return;
            RefreshPathFits();
            Color color = FaintPathColor();
            bool alpha = rawLineKeepsAlpha;
            try
            {
                rawLineKeepsAlpha = true;
                foreach (var entry in Paths.Entries)
                {
                    if (entry == Paths.Chosen || !entry.Here || !entry.Flat || entry.Shape.Points.Count < 2 ||
                        !FlatPathMath.Polyline(entry.Drawn, aspect, 10f / image.height, entry.Smooth, otherFlatLine)) continue;
                    for (int i = 1; i < otherFlatLine.Count; i++)
                    {
                        Vector2 a = FlatPathGui(otherFlatLine[i - 1], aspect, image), b = FlatPathGui(otherFlatLine[i], aspect, image);
                        if (!CanvasPreviewGeometry.ClipLine(visible, ref a, ref b)) continue;
                        RawLine(a, b, FaintPathOutline, 3f); RawLine(a, b, color, 1.5f);
                    }
                }
            }
            finally { rawLineKeepsAlpha = alpha; }
        }

        // ---- with the project ----

        private void ClearPaths()
        {
            Paths.Clear(); pathDragOnCanvas = false;
            if (pathDragKind != 0) EndPathDrag();
            ClearPathHistory(); pathsUnreadable = false; pathNamed = pathWanted = null; pathRows.Clear(); nextPathFits = nextPathReturn = 0;
        }

        private static List<PaintPathEntry> ReadProjectPaths(TextureProject project, out int chosen, out string error)
        {
            chosen = -1; error = null;
            if (project == null || !project.IsSaved) return new List<PaintPathEntry>();
            try { return TextureProjectPathStore.Read(project.Folder, out chosen); }
            catch (Exception ex) { chosen = -1; error = ex.Message; return new List<PaintPathEntry>(); }
        }

        private void SaveProjectPaths()
        {
            if (!Paths.Dirty) return;
            Paths.Keep();
            // A path started before its mesh had a saved identity gets it now.
            foreach (var entry in Paths.Entries)
            {
                foreach (var point in entry.Shape.Points) NamePathHome(point.Home);
                foreach (var bends in entry.Shape.Bends) foreach (var bend in bends) NamePathHome(bend.Home);
            }
            try { TextureProjectPathStore.Write(activeProject.Folder, Paths.Entries, Paths.Chosen, pathsUnreadable); }
            catch (Exception ex) { throw new InvalidOperationException("Textures saved. Paths could not be saved. " + ex.Message, ex); }
            Paths.Dirty = pathsUnreadable = false;
        }

        private void NamePathHome(PaintPathHome home)
        {
            if (home != null && home.Key == null && home.Piece) home.Key = PathGroundOf(null, home.Piece, home.Slot).Home.Key;
        }
    }
}
