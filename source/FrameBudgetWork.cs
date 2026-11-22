using System;
using System.Collections;
using System.Diagnostics;

namespace ClothingFitPreview
{
    // Coalesce cooperative null checkpoints, without reordering or skipping work.
    // Non-null Unity instructions are always forwarded as actual frame waits.
    internal sealed class FrameBudgetWork : IEnumerator, IDisposable
    {
        private readonly IEnumerator work;
        private readonly Func<long> timestamp;
        private readonly long budgetTicks;
        private object current;
        private bool finished, disposed;
        private const int MaximumCheckpoints = 1024;

        internal FrameBudgetWork(IEnumerator work)
            : this(work, Stopwatch.GetTimestamp, Math.Max(1L, Stopwatch.Frequency * 3L / 1000L)) { }

        // Clock injection lets tests verify scheduling without sleeping or relying
        // on machine speed. A single indivisible chunk can exceed the soft budget.
        internal FrameBudgetWork(IEnumerator work, Func<long> timestamp, long budgetTicks)
        {
            if (work == null) throw new ArgumentNullException("work");
            if (timestamp == null) throw new ArgumentNullException("timestamp");
            if (budgetTicks <= 0) throw new ArgumentOutOfRangeException("budgetTicks");
            this.work = work;
            this.timestamp = timestamp;
            this.budgetTicks = budgetTicks;
        }

        public object Current { get { return current; } }

        public bool MoveNext()
        {
            if (finished || disposed) return false;
            long started = timestamp();
            current = null;
            for (int checkpoint = 0; checkpoint < MaximumCheckpoints; checkpoint++)
            {
                if (!work.MoveNext()) { finished = true; return false; }
                current = work.Current;
                if (current != null || timestamp() - started >= budgetTicks) return true;
            }
            // Also bound work if the clock is unusually coarse or not advancing.
            return true;
        }

        public void Reset() { throw new NotSupportedException(); }

        public void Dispose()
        {
            if (disposed) return;
            disposed = finished = true;
            current = null;
            var disposable = work as IDisposable;
            if (disposable != null) disposable.Dispose();
        }
    }
}
