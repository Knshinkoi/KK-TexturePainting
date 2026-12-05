using System;
using System.Collections.Generic;

namespace ClothingFitPreview
{
    // Pixels and Undo data stay in the normal per-texture history. Only identities
    // of individual Undo steps cross document boundaries.
    internal sealed class MultiPaintHistory
    {
        private sealed class Entry
        {
            internal WeakReference Document;
            internal object Before, After;
            internal bool ObserveOnly;
            internal Func<bool,bool> GeometryReady;
            internal Action<bool> MoveGeometry;
            internal Action RefreshGeometry;
            internal bool MemberClosed;
            internal bool Changed { get { return Before != After; } }
        }

        private readonly List<List<Entry>> undo = new List<List<Entry>>();
        private readonly List<List<Entry>> redo = new List<List<Entry>>();
        private List<Entry> pending;
        internal bool IsOpen { get { return pending != null; } }

        internal void Begin(IEnumerable<TexturePaintDocument> documents, TexturePaintDocument viewed = null)
        { Begin(documents,viewed,true,null); }

        internal void BeginNamedStroke(IEnumerable<TexturePaintDocument> documents, TexturePaintDocument viewed, string actionName)
        { Begin(documents,viewed,true,actionName); }

        internal void ApplyPreparedResizes(IList<TexturePaintDocument> docs,IList<Action> installs,TexturePaintDocument viewed)
        {
            Begin(docs,viewed,false);
            try { foreach(var install in installs)install();Commit(); }
            catch { Cancel();throw; }
        }

        private void Begin(IEnumerable<TexturePaintDocument> documents,TexturePaintDocument viewed,bool startStroke,string actionName = null)
        {
            if (IsOpen) throw new InvalidOperationException("Finish the current stroke first.");
            var seen = new HashSet<TexturePaintDocument>();
            pending = new List<Entry>();
            try
            {
                foreach (var doc in documents)
                {
                    if (doc == null || !seen.Add(doc)) continue;
                    if (doc.InStroke) throw new InvalidOperationException("A selected texture already has a stroke in progress.");
                    if(startStroke)doc.BeginNamedStroke(actionName);
                    pending.Add(new Entry { Document = new WeakReference(doc), Before = doc.UndoToken });
                }
                if (viewed != null && !seen.Contains(viewed))
                    pending.Add(new Entry { Document = new WeakReference(viewed), Before = viewed.UndoToken, ObserveOnly = true });
            }
            catch { Cancel(); throw; }
        }

        // By Claude (0.50.123): one Undo step over steps that were already made one texture at a time
        // (Copy texture to moved UVs opens each texture of the material in turn). The texture shown
        // afterwards is observed, so its Ctrl+Z finds this group even when it took no part.
        internal void RecordFinishedGroup(IList<TexturePaintDocument> docs, IList<object> before, IList<object> after, TexturePaintDocument viewed,
            Func<bool,bool> geometryReady = null, Action<bool> moveGeometry = null, Action refreshGeometry = null)
        {
            if (IsOpen || docs == null || before == null || after == null || docs.Count != before.Count || docs.Count != after.Count) return;
            var group = new List<Entry>();
            bool changed = false, sawViewed = false;
            for (int i = 0; i < docs.Count; i++)
            {
                if (docs[i] == null) continue;
                group.Add(new Entry { Document = new WeakReference(docs[i]), Before = before[i], After = after[i] });
                changed |= before[i] != after[i];
                if (docs[i] == viewed) sawViewed = true;
            }
            if (!changed) return;
            group[0].GeometryReady = geometryReady;
            group[0].MoveGeometry = moveGeometry;
            group[0].RefreshGeometry = refreshGeometry;
            if (viewed != null && !sawViewed)
                group.Add(new Entry { Document = new WeakReference(viewed), Before = viewed.UndoToken, After = viewed.UndoToken, ObserveOnly = true });
            undo.Add(group);
            if (undo.Count > 40) Prune(undo, false);
            Prune(redo, true);
        }

        internal void Commit()
        {
            if (!IsOpen) return;
            // Padding can allocate gutter tiles. Finish that work for every target
            // while all strokes can still be rolled back together.
            try
            {
                foreach (var entry in pending)
                {
                    var doc = (TexturePaintDocument)entry.Document.Target;
                    if (doc != null && !entry.ObserveOnly) doc.ApplySkinStrokeSeams();
                }
            }
            catch { Cancel(); throw; }
            bool changed = false;
            foreach (var entry in pending)
            {
                var doc = (TexturePaintDocument)entry.Document.Target;
                if (doc == null) continue;
                if (!entry.ObserveOnly) doc.EndStroke();
                entry.After = doc.UndoToken;
                changed |= entry.Changed;
            }
            if (changed)
            {
                undo.Add(pending);
                if (undo.Count > 40) Prune(undo, false);
                Prune(redo, true);
            }
            pending = null;
        }

        internal void Cancel()
        {
            if (!IsOpen) return;
            foreach (var entry in pending)
            {
                var doc = (TexturePaintDocument)entry.Document.Target;
                if (doc != null && !entry.ObserveOnly) doc.CancelStroke(false);
            }
            pending = null;
        }

        internal void Clear() { Cancel(); undo.Clear(); redo.Clear(); }
        // A new stroke on C can leave a previous group's Redo on A and B.
        // Keep their link for as long as either individual document retains it.
        private static void Prune(List<List<Entry>> groups, bool forward)
        {
            for (int i=groups.Count-1;i>=0;i--)
            {
                bool retained=false;
                foreach (var entry in groups[i])
                {
                    var doc = (TexturePaintDocument)entry.Document.Target;
                    if (entry.Changed && doc != null && doc.KeepsHistoryToken(entry.After, forward))
                    { retained=true; break; }
                }
                if (!retained) groups.RemoveAt(i);
            }
        }
        internal void Forget(TexturePaintDocument closed)
        {
            Predicate<List<Entry>> contains = delegate(List<Entry> group)
            {
                if (group[0].MoveGeometry != null && group.Exists(entry=>entry.Changed && entry.Document.Target==closed))
                { group[0].MemberClosed = true; return false; }
                group.RemoveAll(delegate(Entry entry) { return entry.ObserveOnly && entry.Document.Target == closed; });
                return group.Exists(delegate(Entry entry) { return entry.Document.Target == closed; });
            };
            undo.RemoveAll(contains);
            redo.RemoveAll(contains);
        }
        internal void ForgetPreparedGroup(TexturePaintDocument owner, object token)
        {
            // Observation entries can point at a step from an older group. Only drop
            // the group that actually recorded the discarded preview's own Undo step.
            undo.RemoveAll(group => group.Exists(entry => entry.Changed && entry.Document.Target == owner && entry.After == token));
        }

        // The displayed rows contain labels and lightweight tokens only. Observed strokes may have
        // changed another checked texture while the visible document stayed on the same undo step.
        internal void ReadHistory(TexturePaintDocument active, bool forward, List<TexturePaintDocument.HistoryLine> rows)
        {
            rows.Clear();
            if (active == null) return;
            active.ReadHistory(forward, rows);
            var groups = forward ? redo : undo;
            for (int i = 0; i < groups.Count; i++)
            {
                var group = groups[forward ? i : groups.Count - 1 - i];
                var local = group.Find(entry => entry.Document.Target == active);
                if (local == null) continue;
                int count = 0;
                string first = null;
                bool retained = true;
                foreach (var member in group)
                {
                    if (!member.Changed) continue;
                    var doc = member.Document.Target as TexturePaintDocument;
                    string label = doc == null ? null : doc.DescribeHistoryToken(member.After, forward);
                    if (label == null) { retained = false; break; }
                    count++;
                    if (first == null) first = label;
                }
                if (!retained || first == null) continue;
                int at = rows.FindIndex(line => line.Token == local.After);
                string suffix = count == 1 ? " · 1 checked texture" : " · " + count + " checked textures";
                if (local.Changed)
                {
                    if (at >= 0) rows[at].Text += suffix;
                }
                else
                {
                    if (forward && local.After == active.UndoToken) at = 0;
                    else if (forward && at >= 0) at++;
                    else if (at < 0 && local.After == null && !forward) at = rows.Count;
                    if (at < 0) continue;
                    rows.Insert(at, new TexturePaintDocument.HistoryLine { Text = first + suffix, Token = new object() });
                }
            }
        }

        internal bool CanUndo(TexturePaintDocument active) { return CanMove(active, false); }
        internal bool CanRedo(TexturePaintDocument active) { return CanMove(active, true); }
        internal void Undo(TexturePaintDocument active) { Move(active, false); }
        internal void Redo(TexturePaintDocument active) { Move(active, true); }

        private List<Entry> FindGroup(TexturePaintDocument active, bool forward)
        {
            var history = forward ? redo : undo;
            object top = forward ? active.RedoToken : active.UndoToken;
            for (int index = history.Count - 1; index >= 0; index--)
            {
                List<Entry> found = null;
                foreach (var entry in history[index])
                    if (entry.Document.Target == active)
                    {
                        if (entry.Changed && entry.After == top) { found = history[index]; break; }
                        // The inspected texture may have been outside the stroke.
                        if (index == history.Count - 1 && !entry.Changed && entry.After == active.UndoToken)
                        { found = history[index]; break; }
                    }
                if (found == null) continue;
                // By Claude (0.50.56, audit #6): a shared step that one of its textures no longer has in
                // its own Undo history (pushed out by later edits, or the texture is gone) can never be
                // undone as a whole. Retire the link, so the remaining textures undo their own parts
                // normally instead of staying blocked. A step still present under later edits is kept.
                if (!forward && found[0].MoveGeometry == null && Expired(found)) { history.RemoveAt(index); continue; }
                return found;
            }
            return null;
        }

        private static bool Expired(List<Entry> group)
        {
            foreach (var entry in group)
            {
                if (!entry.Changed || entry.ObserveOnly) continue;
                var doc = (TexturePaintDocument)entry.Document.Target;
                if (doc == null || !doc.KeepsHistoryToken(entry.After, false)) return true;
            }
            return false;
        }

        private bool CanMove(TexturePaintDocument active, bool forward)
        {
            if (active == null || IsOpen) return false;
            var group = FindGroup(active, forward);
            if (group == null) return forward ? active.CanRedo : active.CanUndo;
            if (group[0].MemberClosed) return false;
            foreach (var entry in group)
            {
                if (!entry.Changed) continue;
                var doc = (TexturePaintDocument)entry.Document.Target;
                if (doc == null || doc.InStroke || (forward ? doc.RedoToken : doc.UndoToken) != entry.After) return false;
            }
            return true;
        }

        private void Move(TexturePaintDocument active, bool forward)
        {
            if (!CanMove(active, forward)) return;
            var group = FindGroup(active, forward);
            if (group == null)
            {
                if (forward) active.Redo(); else active.Undo();
                return;
            }
            var paired = group[0];
            if (paired.MoveGeometry != null)
            {
                if (!paired.GeometryReady(forward)) return;
                paired.MoveGeometry(forward);
                int completed = 0;
                try
                {
                    for (; completed < group.Count; completed++)
                    {
                        var entry = group[completed];
                        if (!entry.Changed) continue;
                        var doc = (TexturePaintDocument)entry.Document.Target;
                        if (forward) doc.Redo(); else doc.Undo();
                    }
                }
                catch
                {
                    for(int i=completed-1;i>=0;i--)
                    {
                        var entry=group[i]; if(!entry.Changed)continue;
                        var doc=(TexturePaintDocument)entry.Document.Target;
                        if(forward) doc.Undo(); else doc.Redo();
                    }
                    paired.MoveGeometry(!forward);
                    throw;
                }
                (forward ? redo : undo).Remove(group);
                (forward ? undo : redo).Add(group);
                paired.RefreshGeometry();
                return;
            }
            foreach (var entry in group)
                if (entry.Changed)
                {
                    var doc = (TexturePaintDocument)entry.Document.Target;
                    if (forward) doc.Redo(); else doc.Undo();
                }
            (forward ? redo : undo).Remove(group);
            (forward ? undo : redo).Add(group);
        }
    }
}
