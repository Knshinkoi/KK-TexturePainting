using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private static Dictionary<RoomMesh,Vector2[]> PrepareRoomTileCoordinates(UvRoomPlan plan,
            List<UvIslandRoomLayout.Surface> occupied, ref bool wider)
        {
            var clampedSlots=new HashSet<RoomSlot>();
            foreach(var image in plan.Images)
                foreach(var map in image.Owners)
                    if(!map.Repeat) clampedSlots.Add(map.Owner);

            var result=new Dictionary<RoomMesh,Vector2[]>();
            foreach(var mesh in plan.Meshes)
            {
                var triangles=new List<int>();
                var included=new HashSet<int[]>();
                foreach(var slot in mesh.Slots) if(included.Add(slot.Faces)) triangles.AddRange(slot.Faces);
                int[] faces=triangles.ToArray();
                Vector2[] local=RoomCoordinatesInTile(mesh.Before,faces,mesh.Piece.name);
                result.Add(mesh,local);
                occupied.Add(new UvIslandRoomLayout.Surface(local,faces));
                if(ReferenceEquals(local,mesh.Before)) continue;

                // A clamped mask can share the layout with a repeating main texture.
                // It reads edge pixels outside its canvas. Protect those too, and only
                // expand along an axis on which its original UVs stay inside the image.
                Vector2[] clamped=null;
                included.Clear();
                foreach(var slot in mesh.Slots)
                {
                    if(!clampedSlots.Contains(slot) || !included.Add(slot.Faces)) continue;
                    if(clamped==null) clamped=Array.ConvertAll(mesh.Before, uv =>
                        new Vector2(Mathf.Clamp01(uv.x),Mathf.Clamp01(uv.y)));
                    occupied.Add(new UvIslandRoomLayout.Surface(clamped,slot.Faces));
                    foreach(int vertex in slot.Faces)
                    {
                        Vector2 uv=mesh.Before[vertex];
                        wider &= uv.x>=0f && uv.x<=1f;
                    }
                }
            }
            return result;
        }

        private static Vector2[] RoomCoordinatesInTile(Vector2[] uv,int[] faces,string meshName)
        {
            bool inside=true;
            foreach(int vertex in faces)
            {
                if((uint)vertex>=(uint)uv.Length)
                    throw new InvalidOperationException(meshName+" has a missing UV vertex.");
                Vector2 p=uv[vertex];
                if(!(Math.Abs(p.x)<=10000f && Math.Abs(p.y)<=10000f))
                    throw new InvalidOperationException(meshName+" contains invalid or extreme UV coordinates.");
                inside &= p.x>=0f && p.x<=1f && p.y>=0f && p.y<=1f;
            }
            if(inside) return uv;

            // Translate connected faces together. Wrapping each vertex individually
            // would turn an edge exactly at 1 into 0 and stretch its triangle.
            var islands=new TextureUvIslands(uv.Length,faces);
            var local=(Vector2[])uv.Clone();
            foreach(int[] island in islands.Vertices)
            {
                Vector2 min=uv[island[0]], max=min;
                foreach(int index in island)
                {
                    min=Vector2.Min(min,uv[index]);
                    max=Vector2.Max(max,uv[index]);
                }
                Vector2 tile=new Vector2(Mathf.Floor(min.x),Mathf.Floor(min.y));
                // An island collapsed on the top/right edge of the original tile
                // must still reserve that edge when another island uses a repeat.
                if(min.x==1f && max.x==1f) tile.x=0;
                if(min.y==1f && max.y==1f) tile.y=0;
                if(max.x>tile.x+1f || max.y>tile.y+1f)
                    throw new InvalidOperationException("An island on "+meshName+" crosses a texture repeat boundary. Automatic placement needs each island to fit within one tile.");
                foreach(int index in island) local[index]=uv[index]-tile;
            }
            return local;
        }
    }
}
