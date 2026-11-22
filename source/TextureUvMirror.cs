using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // Pairing is deliberately conservative: equally plausible destinations are
    // left unlinked. Explicit pair picking can resolve them without moving UVs.
    internal static class TextureUvMirror
    {
        internal struct Pair
        {
            internal int A, B, Mask;
        }

        private static long Key(int x, int y)
        {
            return ((long)x << 32) | (uint)y;
        }

        internal static List<Pair> Find(Vector2[] points, ICollection<int> pool,
            Vector2 scale, Vector2 offset, Vector2 center, int axes, float tolerance)
        {
            var buckets = new Dictionary<long, List<int>>();
            var mapped = new Vector2[points.Length];
            foreach (int id in pool)
            {
                var p = mapped[id] = Vector2.Scale(points[id], scale) + offset;
                long key = Key(Mathf.FloorToInt(p.x / tolerance), Mathf.FloorToInt(p.y / tolerance));
                List<int> bucket;
                if (!buckets.TryGetValue(key, out bucket))
                    buckets[key] = bucket = new List<int>();
                bucket.Add(id);
            }
            var result = new List<Pair>();
            for (int mask = 1; mask < 4; mask++)
            {
                if ((mask & axes) != mask)
                    continue;
                var partners = new Dictionary<int, int>();
                foreach (int id in pool)
                {
                    Vector2 target = mapped[id];
                    if ((mask & 1) != 0)
                        target.x = 2 * center.x - target.x;
                    if ((mask & 2) != 0)
                        target.y = 2 * center.y - target.y;
                    int cx = Mathf.FloorToInt(target.x / tolerance), cy = Mathf.FloorToInt(target.y / tolerance);
                    float best = tolerance * tolerance, second = float.MaxValue;
                    int found = -1;
                    for (int y = cy - 1; y <= cy + 1; y++)
                        for (int x = cx - 1; x <= cx + 1; x++)
                        {
                            List<int> bucket;
                            if (!buckets.TryGetValue(Key(x, y), out bucket))
                                continue;
                            foreach (int candidate in bucket)
                            {
                                float distance = (mapped[candidate] - target).sqrMagnitude;
                                if (distance < best)
                                {
                                    second = best;
                                    best = distance;
                                    found = candidate;
                                }
                                else if (distance < second)
                                    second = distance;
                            }
                        }
                    partners[id] = found >= 0 && second - best >= 1e-12f ? found : -1;
                }
                foreach (int a in pool)
                {
                    int b = partners[a];
                    if (b >= a && partners[b] == a)
                        result.Add(new Pair { A = a, B = b, Mask = mask });
                }
            }
            return result;
        }

        // One driver per linked group prevents a four-way match from applying
        // several conflicting deltas. Reflections change only the movement;
        // pre-existing asymmetry is retained in the original coordinates.
        internal static void Apply(Vector2[] original, Vector2[] next,
            HashSet<int> selected, int clicked, List<Pair> pairs)
        {
            var edges = new Dictionary<int, List<Pair>>();
            foreach (var pair in pairs)
            {
                List<Pair> list;
                if (!edges.TryGetValue(pair.A, out list))
                    edges[pair.A] = list = new List<Pair>();
                list.Add(pair);
                if (pair.A != pair.B)
                {
                    if (!edges.TryGetValue(pair.B, out list))
                        edges[pair.B] = list = new List<Pair>();
                    list.Add(pair);
                }
            }
            var visited = new HashSet<int>();
            var input = (Vector2[])next.Clone();
            foreach (int seed in edges.Keys)
            {
                if (visited.Contains(seed))
                    continue;
                var masks = new Dictionary<int, int>();
                var queue = new List<int>();
                masks[seed] = 0;
                queue.Add(seed);
                visited.Add(seed);
                int constraints = 0;
                for (int head = 0; head < queue.Count; head++)
                {
                    int a = queue[head];
                    foreach (var pair in edges[a])
                    {
                        int b = pair.A == a ? pair.B : pair.A, mask = masks[a] ^ pair.Mask, previous;
                        if (masks.TryGetValue(b, out previous))
                        {
                            constraints |= previous ^ mask;
                            continue;
                        }
                        masks[b] = mask;
                        queue.Add(b);
                        visited.Add(b);
                    }
                }
                int driver = -1;
                float nearest = float.MaxValue;
                foreach (int id in queue)
                {
                    if (!selected.Contains(id))
                        continue;
                    float distance = clicked >= 0 && clicked < original.Length ? (original[id] - original[clicked]).sqrMagnitude : id;
                    if (distance < nearest)
                    {
                        driver = id;
                        nearest = distance;
                    }
                }
                if (driver < 0)
                    continue;
                Vector2 delta = input[driver] - original[driver];
                if ((constraints & 1) != 0)
                    delta.x = 0;
                if ((constraints & 2) != 0)
                    delta.y = 0;
                foreach (int id in queue)
                {
                    int mask = masks[id] ^ masks[driver];
                    var movement = delta;
                    if ((mask & 1) != 0)
                        movement.x = -movement.x;
                    if ((mask & 2) != 0)
                        movement.y = -movement.y;
                    next[id] = original[id] + movement;
                }
            }
        }
    }
}
