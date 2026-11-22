using System;
using System.Collections.Generic;
using System.Threading;

namespace ClothingFitPreview
{
    // By Claude (0.43.40): Brush selection on the 3D model runs on one background
    // thread. A large brush selects hundreds of thousands of texels per stroke; on
    // the game thread that work only got 6 ms per frame and finished seconds after
    // the mouse was released. The game thread still does everything that touches
    // Unity (ray picking, capturing blocker meshes); the worker only runs the pure
    // math in TexturePaintSurface.StampSelection, holding the surface's
    // SelectionSync lock so a mesh re-capture can never change it underneath.
    // Batches run in the order they were queued; a queued job on the game thread
    // waits for its batch, so Undo, the end of the stroke and cancellation keep
    // their usual order. One thread, reused; no allocations beyond the batch lists.
    internal sealed class TexturePaintSelectionWorker : IDisposable
    {
        internal sealed class Batch
        {
            internal TexturePaintDocument Owner;
            internal byte[] Mask;
            internal TexturePaintSurface Mesh;
            internal readonly List<TexturePaintSurface.Hit> Hits = new List<TexturePaintSurface.Hit>();
            internal readonly List<UnityEngine.Vector3> Views = new List<UnityEngine.Vector3>();
            internal readonly List<float> Radii = new List<float>();
            internal readonly List<bool> Mirrored = new List<bool>();
            internal readonly List<TexturePaintSurface.TexelBlocked> Blockers = new List<TexturePaintSurface.TexelBlocked>();
            internal bool Erase;
            internal TexturePaintSurface.SelectionRejects Rejects;
            internal volatile bool Cancel, Done;
            internal Exception Error;
        }

        private readonly object gate = new object();
        private readonly Queue<Batch> queue = new Queue<Batch>();
        private Thread thread;
        private bool stopping;

        internal void Submit(Batch batch)
        {
            lock (gate)
            {
                if (stopping) { batch.Done = true; return; }
                queue.Enqueue(batch);
                if (thread == null)
                {
                    thread = new Thread(Loop) { IsBackground = true, Name = "Clothing Fit selection (By Claude)" };
                    thread.Start();
                }
                Monitor.Pulse(gate);
            }
        }

        // Stops a batch and waits (briefly) until the worker has left it: the
        // worker checks Cancel every 256 texels, so this is normally immediate.
        internal static void CancelAndWait(Batch batch)
        {
            batch.Cancel = true;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!batch.Done && clock.ElapsedMilliseconds < 2000) Thread.Sleep(0);
        }

        private void Loop()
        {
            while (true)
            {
                Batch batch;
                lock (gate)
                {
                    while (queue.Count == 0 && !stopping) Monitor.Wait(gate);
                    if (stopping) { while (queue.Count != 0) queue.Dequeue().Done = true; return; }
                    batch = queue.Dequeue();
                }
                try { Run(batch); }
                catch (Exception error) { batch.Error = error; }
                finally { batch.Done = true; }
            }
        }

        private static void Run(Batch batch)
        {
            lock (batch.Mesh.SelectionSync)
            {
                for (int i = 0; i < batch.Hits.Count; i++)
                {
                    if (batch.Cancel || batch.Owner.ColorSelectionMask != batch.Mask) return;
                    foreach (int work in batch.Mesh.StampSelection(batch.Owner, batch.Hits[i], batch.Views[i], batch.Radii[i], batch.Erase,
                        batch.Blockers[i], batch.Rejects, batch.Mirrored[i]))
                        if (batch.Cancel) return;
                }
            }
        }

        public void Dispose()
        {
            lock (gate) { stopping = true; Monitor.PulseAll(gate); }
        }
    }
}
