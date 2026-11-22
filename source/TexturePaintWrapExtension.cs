using System.Collections.Generic;
namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintWrapPatch
    {
        private struct BendVisit { internal int Face, Order; internal float Cost; }
        private sealed class BendQueue
        {
            private readonly List<BendVisit> items = new List<BendVisit>();
            private int order;
            internal int Count { get { return items.Count; } }
            private static bool Less(BendVisit a, BendVisit b)
            { return a.Cost < b.Cost || (a.Cost == b.Cost && a.Order < b.Order); }
            internal void Push(int face, float cost)
            {
                var value = new BendVisit { Face = face, Cost = cost, Order = order++ };
                int at = items.Count;
                items.Add(value);
                while (at > 0)
                {
                    int parent = (at - 1) / 2;
                    if (!Less(value, items[parent])) break;
                    items[at] = items[parent]; at = parent;
                }
                items[at] = value;
            }
            internal BendVisit Pop()
            {
                BendVisit first = items[0], last = items[items.Count - 1];
                items.RemoveAt(items.Count - 1);
                if (items.Count == 0) return first;
                int at = 0;
                while (at * 2 + 1 < items.Count)
                {
                    int child = at * 2 + 1;
                    if (child + 1 < items.Count && Less(items[child + 1], items[child])) child++;
                    if (!Less(items[child], last)) break;
                    items[at] = items[child]; at = child;
                }
                items[at] = last;
                return first;
            }
        }
    }
}
