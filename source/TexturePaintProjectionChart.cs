using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // A view projection can reach a steeply sloped face well outside the
    // ordinary brush's sphere. Bound it in the view plane, then let the same
    // depth and alpha tests as a projected stroke decide which pixels show.
    internal sealed class TexturePaintProjectionChart : ITexturePaintWrapMap
    {
        private readonly TexturePaintSurface mesh;
        private readonly Vector3 origin,right,up;
        private readonly float reach;
        internal TexturePaintProjectionChart(TexturePaintSurface mesh,Vector3 origin,Vector3 right,Vector3 up,float reach)
        {
            this.mesh=mesh; this.origin=origin; this.right=right; this.up=up; this.reach=reach;
        }
        public TexturePaintWrapMode Mode { get { return TexturePaintWrapMode.Legacy; } }
        public Vector2 DiskCenter { get { return Vector2.zero; } }
        public Vector2 DiskRotation { get { return Vector2.right; } }
        public IEnumerable<int> Faces
        {
            get
            {
                for (int i=0;i<mesh.Triangles.Length;i+=3)
                {
                    Vector2 a=Point(i), b=Point(i+1), c=Point(i+2);
                    if (a.x>reach && b.x>reach && c.x>reach || a.x< -reach && b.x< -reach && c.x< -reach ||
                        a.y>reach && b.y>reach && c.y>reach || a.y< -reach && b.y< -reach && c.y< -reach) continue;
                    yield return i/3;
                }
            }
        }
        private Vector2 Point(int index)
        {
            var d=mesh.Positions[mesh.Triangles[index]]-origin;
            return new Vector2(Vector3.Dot(d,right),Vector3.Dot(d,up));
        }
        public bool TryGetTriangle(int face,out Vector2 a,out Vector2 b,out Vector2 c)
        {
            int i=face*3;
            a=Point(i); b=Point(i+1); c=Point(i+2);
            return true;
        }
        public bool TryGetSurfaceDistances(int face,out float a,out float b,out float c)
        {
            a=b=c=0;
            return true;
        }
        internal static TexturePaintGpuNative.Triangle[] Project(TexturePaintSurface mesh,TexturePaintDocument doc,
            TexturePaintSurface.Hit hit,float radius,Vector3 right,Vector3 up,TextureBrushShape shape,float depth)
        {
            float reach=radius;
            if (depth>0) reach*=1+((mesh.Bounds.center-hit.Point).magnitude+mesh.Bounds.extents.magnitude)/depth;
            var chart=new TexturePaintProjectionChart(mesh,hit.Point,right,up,reach);
            return mesh.PrepareGpuDab(hit,reach,right,up,doc.Width,doc.Height,shape,false,0,chart);
        }
    }
}
