using System;
using System.Threading;

namespace ClothingFitPreview
{
    // By Claude (0.50.7): shares independent bake work (points for the ray effects, texture row
    // strips for the per-pixel effects) out over several threads. Two processor cores stay free
    // for the game; at most 8 threads. Work is handed out in small blocks, and the first error
    // (or a cancel) stops the other threads and is thrown to the caller.
    internal static class BakeParallel
    {
        internal static int Threads { get { return Math.Max(1, Math.Min(8, Environment.ProcessorCount - 2)); } }

        internal static void For(int count, Action<int> body, Func<bool> cancel) { For(count, 32, body, cancel); }

        internal static void For(int count, int block, Action<int> body, Func<bool> cancel)
        {
            if (count <= 0) return;
            block = Math.Max(1, block);
            int threads = Math.Min(Threads, (count + block - 1) / block);
            int next = 0, stop = 0; Exception error = null; object gate = new object();
            ThreadStart run = delegate
            {
                try
                {
                    while (Thread.VolatileRead(ref stop) == 0)
                    {
                        int first = Interlocked.Add(ref next, block) - block;
                        if (first >= count) break;
                        if (cancel != null && cancel()) throw new OperationCanceledException();
                        int last = Math.Min(count, first + block);
                        for (int k = first; k < last; k++) body(k);
                    }
                }
                catch (Exception ex) { lock (gate) { if (error == null) error = ex; } Interlocked.Exchange(ref stop, 1); }
            };
            if (threads <= 1) run();
            else
            {
                var workers = new Thread[threads - 1];
                for (int t = 0; t < workers.Length; t++) { workers[t] = new Thread(run) { IsBackground = true, Name = "Clothing Fit bake (By Claude)" }; workers[t].Start(); }
                run();
                foreach (var worker in workers) worker.Join();
            }
            if (error != null)
            {
                if (error is OperationCanceledException) throw new OperationCanceledException();
                throw new InvalidOperationException(error.Message, error);
            }
        }

        // Row strips for a texture of the given height: about four per thread, at least 16 rows.
        internal static int Strip(int height) { return Math.Max(16, (height + Threads * 4 - 1) / (Threads * 4)); }
    }
}
