using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // A private geometry snapshot for one joined brush chart. Documents, UVs,
    // renderers and game meshes retain their original ownership.
    internal sealed class MultiWrapGeometry
    {
        private sealed class Part
        {
            internal TexturePaintSurface Surface;
            internal Vector3[] Positions;
            internal int[] Triangles;
            internal BrushSurface Tree;
            internal PaintCutout Cutout;
            internal Bounds Bounds;
            internal int Revision, FaceOffset, FaceCount;
        }
        internal sealed class Blocker
        {
            internal Vector3[] Positions;
            internal int[] Triangles;
            internal BrushSurface Original;
            private BrushSurface tree;
            internal BrushSurface Tree
            {
                get
                {
                    if (tree == null) tree = new BrushSurface(Positions, Triangles);
                    // A painting mask can refresh while its held geometry stays
                    // unchanged. Always use the source's current cutout object.
                    tree.Cutout = Original.Cutout;
                    return tree;
                }
            }
            internal Bounds Bounds;
            internal int Component;
        }
        internal sealed class PreparedPatch
        {
            private sealed class PartMap : ITexturePaintWrapMap
            {
                internal TexturePaintWrapPatch Patch;
                internal int Offset;
                internal readonly List<int> LocalFaces = new List<int>();
                public IEnumerable<int> Faces { get { return LocalFaces; } }
                public TexturePaintWrapMode Mode { get { return Patch.Mode; } }
                public Vector2 DiskCenter { get { return Patch.DiskCenter; } }
                public Vector2 DiskRotation { get { return Patch.DiskRotation; } }
                public bool TryGetTriangle(int face, out Vector2 a, out Vector2 b, out Vector2 c)
                { return Patch.TryGetTriangle(face + Offset, out a, out b, out c); }
                public bool TryGetSurfaceDistances(int face,out float a,out float b,out float c)
                { return Patch.TryGetSurfaceDistances(face+Offset,out a,out b,out c); }
            }
            private readonly Dictionary<TexturePaintSurface,PartMap> maps = new Dictionary<TexturePaintSurface,PartMap>();
            private readonly MultiWrapGeometry geometry;
            internal readonly TexturePaintWrapPatch Patch;
            internal readonly int Component;
            internal readonly float WorldReach;
            internal PreparedPatch(MultiWrapGeometry owner, TexturePaintWrapPatch patch, int component, Vector3 center)
            {
                geometry = owner; Patch = patch; Component = component;
                float reachSquared = 0;
                foreach (int globalFace in patch.Faces)
                {
                    Part part = owner.parts[owner.faceParts[globalFace]];
                    PartMap map;
                    if (!maps.TryGetValue(part.Surface, out map))
                    {
                        map = new PartMap { Patch = patch, Offset = part.FaceOffset };
                        maps.Add(part.Surface, map);
                    }
                    map.LocalFaces.Add(globalFace - part.FaceOffset);
                    for (int corner = 0; corner < 3; corner++)
                    {
                        int vertex = owner.Geometry.Triangles[globalFace * 3 + corner];
                        reachSquared = Mathf.Max(reachSquared, (owner.Geometry.Positions[vertex] - center).sqrMagnitude);
                    }
                }
                WorldReach = Mathf.Sqrt(reachSquared);
            }
            internal ITexturePaintWrapMap ForSurface(TexturePaintSurface surface)
            { PartMap map; return maps.TryGetValue(surface, out map) ? map : null; }

            internal int WriteSmearChart(MultiGpuGeometryBook book, ref TexturePaintGpuNative.LookupChart[] chart)
            {
                var faces = Patch.Faces;
                if (chart.Length < faces.Count)
                    Array.Resize(ref chart, Math.Max(faces.Count, chart.Length * 2));
                Part last = null;
                int offset = 0;
                for (int i = 0; i < faces.Count; i++)
                {
                    int face = faces[i];
                    var part = geometry.parts[geometry.faceParts[face]];
                    if (part != last)
                    {
                        offset = book.StartFace(part.Surface) - part.FaceOffset;
                        last = part;
                    }
                    if (!Patch.TryGetTriangle(face, out chart[i].A, out chart[i].B, out chart[i].C))
                        throw new InvalidOperationException("A checked face could not be located in the Smear chart.");
                    chart[i].SceneFace = face + offset;
                }
                return faces.Count;
            }

            internal bool TrySmearPosition(TexturePaintSurface surface, TexturePaintSurface.Hit hit, out Vector2 point)
            {
                point = Vector2.zero;
                TexturePaintSurface.Hit mapped;
                return geometry.TryGetCombinedHit(surface, hit, out mapped) && Patch.TryMap(mapped.Face, mapped.Point, out point);
            }

            internal bool TrySmearDonor(Vector2 point, out TexturePaintSurface surface, out int face, out Vector3 bary)
            {
                surface = null;
                if (!Patch.TryFindChartFace(point, out face, out bary)) return false;
                Part part = geometry.parts[geometry.faceParts[face]];
                surface = part.Surface;
                face -= part.FaceOffset;
                return true;
            }
        }

        private readonly List<Part> parts = new List<Part>();
        private readonly Dictionary<TexturePaintSurface,Part> lookup = new Dictionary<TexturePaintSurface,Part>();
        private readonly int[] faceParts, components;
        private readonly TexturePaintWrapTopology topology;
        internal TexturePaintWrapTopology Topology { get { return topology; } }
        internal int FirstFace(TexturePaintSurface source) { return parts.Find(p => p.Surface == source).FaceOffset; }
        private readonly float seamDistance, cornerLimit;
        private List<Blocker> blockers;
        private Dictionary<TexturePaintSurface,List<Bounds>> smearJoins;
        internal readonly TexturePaintSurface Geometry;

        internal MultiWrapGeometry(IList<TexturePaintSurface> surfaces)
        {
            seamDistance = TexturePaintWrapTopology.SeamJoinDistance;
            cornerLimit = TexturePaintWrapTopology.MaximumCorner;
            int vertexCount = 0, faceCount = 0;
            foreach (var source in surfaces)
            {
                if (source == null || source.Surface == null || source.Positions == null || source.Triangles == null)
                    throw new InvalidOperationException("A checked mesh has no captured surface for wrapping.");
                if (lookup.ContainsKey(source)) throw new InvalidOperationException("A checked surface was included twice in the wrap group.");
                var part = new Part { Surface = source, Positions = source.Positions, Triangles = source.Triangles,
                    Tree = source.Surface, Cutout = source.Surface.Cutout, Bounds = source.Bounds,
                    Revision = source.Surface.Revision, FaceOffset = faceCount, FaceCount = source.Triangles.Length / 3 };
                parts.Add(part); lookup.Add(source, part);
                vertexCount = checked(vertexCount + source.Positions.Length);
                faceCount = checked(faceCount + part.FaceCount);
            }
            Geometry = new TexturePaintSurface { Triangles = new int[checked(faceCount * 3)] };
            faceParts = new int[faceCount]; components = new int[faceCount];
            var positions = new List<Vector3>(Math.Min(vertexCount, Geometry.Triangles.Length));
            for (int index = 0; index < parts.Count; index++)
            {
                Part part = parts[index];
                // A material slot may reference only a small portion of a mesh.
                // Copy only its used vertices; do not duplicate the whole body
                // once for every checked material.
                var vertexMap = new Dictionary<int,int>();
                for (int i = 0; i < part.Triangles.Length; i++)
                {
                    int original = part.Triangles[i], combined;
                    if (!vertexMap.TryGetValue(original, out combined))
                    {
                        combined = positions.Count; positions.Add(part.Positions[original]); vertexMap.Add(original, combined);
                    }
                    Geometry.Triangles[part.FaceOffset * 3 + i] = combined;
                }
                for (int face = 0; face < part.FaceCount; face++) faceParts[part.FaceOffset + face] = index;
            }
            Geometry.Positions = positions.ToArray();
            // The topology joins only accepted complete boundary edges. It does
            // not weld all nearby vertices belonging to different garments.
            topology = new TexturePaintWrapTopology(Geometry, faceParts);
            int component = 0;
            var pending = new Stack<int>();
            for (int face = 0; face < faceCount; face++)
            {
                if (components[face] != 0) continue;
                components[face] = ++component; pending.Push(face);
                while (pending.Count != 0)
                {
                    int current = pending.Pop();
                    for (int edge = 0; edge < 3; edge++)
                    {
                        int next = topology.Neighbours[current, edge];
                        if (next < 0 || components[next] != 0) continue;
                        components[next] = component; pending.Push(next);
                    }
                }
            }
        }

        internal bool Matches(IList<TexturePaintSurface> surfaces)
        {
            if (surfaces.Count != parts.Count || seamDistance != TexturePaintWrapTopology.SeamJoinDistance || cornerLimit != TexturePaintWrapTopology.MaximumCorner) return false;
            for (int i = 0; i < parts.Count; i++)
            {
                var part = parts[i]; var source = surfaces[i];
                if (source != part.Surface || source.Positions != part.Positions || source.Triangles != part.Triangles ||
                    source.Surface != part.Tree || source.Surface.Revision != part.Revision || source.Surface.Cutout != part.Cutout) return false;
            }
            return true;
        }

        // Only used to retain a visual outline while a similar pose is refitted.
        // The paint chart still checks the exact geometry snapshot.
        internal bool SamePreviewReceivers(MultiWrapGeometry other, float drift)
        {
            if (other == null || other.parts.Count != parts.Count) return false;
            float squared = drift * drift;
            for (int i = 0; i < parts.Count; i++)
            {
                Part a = parts[i], b = other.parts[i];
                if (a.Surface != b.Surface || a.Tree != b.Tree || a.Triangles != b.Triangles || a.Positions != b.Positions ||
                    a.Cutout != b.Cutout || (a.Bounds.center - b.Bounds.center).sqrMagnitude > squared ||
                    (a.Bounds.extents - b.Bounds.extents).sqrMagnitude > squared) return false;
            }
            return true;
        }

        // By Claude (0.43.47): true when other joins exactly the same faces of the same
        // checked surfaces into the same numbered wrap groups (its positions may differ).
        // The multi-mesh GPU scene only stores these group numbers.
        internal bool SameComponents(MultiWrapGeometry other)
        {
            if (other == null || other.parts.Count != parts.Count || other.components.Length != components.Length) return false;
            for (int i = 0; i < parts.Count; i++)
                if (other.parts[i].Surface != parts[i].Surface || other.parts[i].FaceOffset != parts[i].FaceOffset || other.parts[i].FaceCount != parts[i].FaceCount) return false;
            for (int i = 0; i < components.Length; i++) if (other.components[i] != components[i]) return false;
            return true;
        }
        internal int ComponentFor(TexturePaintSurface surface, int face)
        {
            Part part;
            if (!lookup.TryGetValue(surface, out part) || face < 0 || face >= part.FaceCount)
                throw new TexturePaintWrapException("The wrapped stroke no longer has its original checked surface.");
            return components[part.FaceOffset + face];
        }

        internal bool NearSmearJoin(TexturePaintSurface surface, Vector3 point, float radius)
        {
            if (smearJoins == null)
            {
                smearJoins = new Dictionary<TexturePaintSurface,List<Bounds>>();
                for (int face = 0; face < faceParts.Length; face++)
                for (int edge = 0; edge < 3; edge++)
                {
                    int neighbor = topology.Next(face, edge);
                    if (neighbor < 0 || faceParts[neighbor] == faceParts[face]) continue;
                    var owner = parts[faceParts[face]].Surface;
                    List<Bounds> joins;
                    if (!smearJoins.TryGetValue(owner, out joins))
                        smearJoins.Add(owner, joins = new List<Bounds>());
                    var bounds = new Bounds(Geometry.Positions[Geometry.Triangles[face * 3 + edge]], Vector3.zero);
                    bounds.Encapsulate(Geometry.Positions[Geometry.Triangles[face * 3 + (edge + 1) % 3]]);
                    joins.Add(bounds);
                }
            }
            List<Bounds> edges;
            if (surface == null || !smearJoins.TryGetValue(surface, out edges)) return false;
            float squared = radius * radius;
            foreach (Bounds edge in edges)
                if (edge.SqrDistance(point) <= squared) return true;
            return false;
        }

        internal PreparedPatch CreatePatch(TexturePaintSurface source, TexturePaintSurface.Hit hit, float radius,
            Vector3 right, Vector3 up, float maximumBend, TexturePaintWrapMode mode=TexturePaintWrapMode.Legacy,Func<TexturePaintSurface,int,Vector3,bool> receiver=null)
        {
            TexturePaintSurface.Hit combinedHit;
            if (!TryGetCombinedHit(source, hit, out combinedHit))
                throw new TexturePaintWrapException("Move the brush onto a checked surface before wrapping.");
            Func<int,Vector3,bool> accepts=receiver==null?null:(Func<int,Vector3,bool>)delegate(int face,Vector3 bary)
            { Part owner=parts[faceParts[face]];return receiver(owner.Surface,face-owner.FaceOffset,bary); };
            var patch = TexturePaintWrapPatch.Create(Geometry, combinedHit, radius, right, up, maximumBend, topology, mode,accepts);
            return new PreparedPatch(this, patch, components[combinedHit.Face], combinedHit.Point);
        }

        internal bool PathFacesMeet(TexturePaintSurface first, TexturePaintSurface.Hit start, TexturePaintSurface last,
            TexturePaintSurface.Hit end, TexturePaintPathPatch patch)
        {
            TexturePaintSurface.Hit a, b;
            if (!TryGetCombinedHit(first, start, out a) || !TryGetCombinedHit(last, end, out b) || components[a.Face] != components[b.Face])
                return false;
            patch.Collect(Geometry, a.Face, a.Point, b.Point, b.Face, topology);
            return patch.Contains(b.Face);
        }

        internal bool TryGetCombinedHit(TexturePaintSurface source, TexturePaintSurface.Hit hit,
            out TexturePaintSurface.Hit combinedHit)
        {
            combinedHit = hit;
            Part part;
            if (source == null || !lookup.TryGetValue(source, out part) || hit.Face < 0 || hit.Face >= part.FaceCount)
                return false;
            combinedHit.Face += part.FaceOffset;
            return true;
        }

        internal TexturePaintStampFitRequest CaptureStampFit(TexturePaintSurface source, TexturePaintSurface.Hit hit,
            float radius, Vector3 right, Vector3 up, float maximumBend, TextureBrushShape shape, float aspect)
        {
            TexturePaintSurface.Hit combinedHit;
            if (!TryGetCombinedHit(source, hit, out combinedHit)) return null;
            return TexturePaintStampFitRequest.CaptureWithTopology(Geometry, combinedHit, radius, right, up,
                maximumBend, shape, aspect, topology);
        }

        internal PreparedPatch PartitionPatch(TexturePaintSurface source, TexturePaintSurface.Hit hit, TexturePaintWrapPatch patch)
        {
            return new PreparedPatch(this, patch, ComponentFor(source, hit.Face), hit.Point);
        }

        // CPU fallback needs the same connected-component exclusion as the GPU.
        // These trees are created lazily, once per geometry snapshot, and retain
        // their original vertex indices so existing alpha cutouts still apply.
        internal IEnumerable<Blocker> OtherComponents(int component)
        {
            if (blockers == null)
            {
                blockers = new List<Blocker>();
                foreach (var part in parts)
                {
                    var groups = new Dictionary<int,List<int>>();
                    for (int face = 0; face < part.FaceCount; face++)
                    {
                        int id = components[part.FaceOffset + face]; List<int> triangles;
                        if (!groups.TryGetValue(id, out triangles)) groups.Add(id, triangles = new List<int>());
                        int at = face * 3;
                        triangles.Add(part.Triangles[at]); triangles.Add(part.Triangles[at + 1]); triangles.Add(part.Triangles[at + 2]);
                    }
                    foreach (var group in groups)
                    {
                        blockers.Add(new Blocker { Positions = part.Positions, Triangles = group.Value.ToArray(),
                            Original = part.Tree, Bounds = part.Surface.Bounds, Component = group.Key });
                    }
                }
            }
            foreach (var blocker in blockers) if (blocker.Component != component) yield return blocker;
        }
    }
}
