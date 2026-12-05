using System;
using System.Runtime.InteropServices;

namespace ClothingFitPreview
{
    // By Claude (0.43.19): reads how much memory the game and the computer have
    // left. Used to warn the user to save before the game could run out and
    // close without warning. Every reading is optional: a value is -1 when
    // Windows or Mono cannot report it.
    internal static class MemoryGuard
    {
        internal struct Reading
        {
            internal long CommitLeft, CommitLimit, PhysicalLeft, PhysicalTotal, ProcessPrivate, MonoHeap, MonoUsed;
            internal int MemoryLoad;
        }

#pragma warning disable 0169, 0649 // Filled in by Windows.
        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatusEx
        {
            internal uint Length, MemoryLoad;
            internal ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessMemoryCounters
        {
            internal uint Size, PageFaultCount;
            internal UIntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage,
                QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage, PrivateUsage;
        }

#pragma warning restore 0169, 0649

        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo")] private static extern bool GetProcessMemoryInfo(IntPtr process, ref ProcessMemoryCounters counters, uint size);
        [DllImport(PaintGameTarget.MonoRuntime)] private static extern long mono_gc_get_heap_size();
        [DllImport(PaintGameTarget.MonoRuntime)] private static extern long mono_gc_get_used_size();

        private static bool systemFailed, processFailed, monoFailed;

        internal static Reading Read()
        {
            var reading = new Reading { CommitLeft = -1, CommitLimit = -1, PhysicalLeft = -1, PhysicalTotal = -1, ProcessPrivate = -1, MonoHeap = -1, MonoUsed = -1, MemoryLoad = -1 };
            if (!systemFailed)
            {
                try
                {
                    var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf(typeof(MemoryStatusEx)) };
                    if (GlobalMemoryStatusEx(ref status))
                    {
                        reading.MemoryLoad = (int)status.MemoryLoad;
                        reading.PhysicalLeft = (long)status.AvailPhys; reading.PhysicalTotal = (long)status.TotalPhys;
                        reading.CommitLeft = (long)status.AvailPageFile; reading.CommitLimit = (long)status.TotalPageFile;
                    }
                }
                catch (Exception) { systemFailed = true; }
            }
            if (!processFailed)
            {
                try
                {
                    var counters = new ProcessMemoryCounters { Size = (uint)Marshal.SizeOf(typeof(ProcessMemoryCounters)) };
                    if (GetProcessMemoryInfo(GetCurrentProcess(), ref counters, counters.Size)) reading.ProcessPrivate = (long)counters.PrivateUsage.ToUInt64();
                }
                catch (Exception) { processFailed = true; }
            }
            if (!monoFailed)
            {
                try { reading.MonoHeap = mono_gc_get_heap_size(); reading.MonoUsed = mono_gc_get_used_size(); }
                catch (Exception) { monoFailed = true; reading.MonoHeap = reading.MonoUsed = -1; }
            }
            return reading;
        }

        // Windows refuses new memory once the commit limit is reached; the
        // game then closes. Nearly full physical memory makes that close.
        internal const long CommitWarnBytes = 2L << 30;
        internal const int MemoryLoadWarnPercent = 95;
        internal static bool Low(Reading r)
        {
            return (r.CommitLeft >= 0 && r.CommitLeft < CommitWarnBytes) || (r.MemoryLoad >= MemoryLoadWarnPercent);
        }

        internal static string Gb(long bytes) { return bytes < 0 ? "?" : (bytes / (1024.0 * 1024 * 1024)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " GB"; }

        internal static string Describe(Reading r)
        {
            return "game " + Gb(r.ProcessPrivate) + " (Mono heap " + Gb(r.MonoHeap) + ", in use " + Gb(r.MonoUsed) + ")" +
                " · computer " + (r.MemoryLoad < 0 ? "?" : r.MemoryLoad + "%") + " used, " + Gb(r.PhysicalLeft) + " free" +
                " · " + Gb(r.CommitLeft) + " left before the Windows limit";
        }
    }
}
