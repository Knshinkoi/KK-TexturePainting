using System;
using System.IO;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // One transparent repeat, in native texture coordinates. Frame buffers become
    // immutable on commit. All pointer previews are rendered into a scratch frame.
    internal sealed class BorderCanvas
    {
        private sealed class Frame
        {
            internal readonly int W,H;
            internal readonly byte[] Pixels;
            internal Frame(int w,int h,byte[] pixels) { W=w; H=h; Pixels=pixels; }
        }
        private sealed class Image
        {
            internal Frame Source, Base, Result;
            internal string Name;
            internal BorderPlacement Pose, Initial;
        }
        private Image pending, last;
        private Frame frame;
        private readonly List<Frame> undo=new List<Frame>(),redo=new List<Frame>();
        private readonly List<BorderPlacement> previous=new List<BorderPlacement>(),next=new List<BorderPlacement>();
        private byte[] scratch;
        private bool preview, needsStamp, wrap=true;
        internal int Revision {get; private set;}
        internal int Width { get {return frame.W;} }
        internal int Height { get {return frame.H;} }
        internal bool Wrap
        {
            get {return wrap;}
            set {if(wrap!=value){wrap=value; if(Placing)Pose=Pose;}}
        }
        internal bool Placing { get {return pending!=null;} }
        internal bool CanAdjust { get {return !Placing && last!=null && last.Result==frame;} }
        internal string ImageName { get {return pending.Name;} }
        internal BorderPlacement Pose
        {
            get {return pending.Pose;}
            set
            {
                float cap=Math.Min(8192,4*Math.Max(Width,Height));
                if(value.Locked && (value.W>cap || value.H>cap))
                {
                    float scale=cap/Math.Max(value.W,value.H);
                    value.W*=scale;value.H*=scale;
                }
                value.W=Mathf.Clamp(value.W,1,cap);value.H=Mathf.Clamp(value.H,1,cap);
                value.X=Wrap?Mathf.Repeat(value.X,Width):Mathf.Clamp(value.X,0,Width);
                value.Y=Mathf.Clamp(value.Y,0,Height);
                pending.Pose=value; needsStamp=true; Revision++;
            }
        }
        internal bool CanUndo {get {return Placing?previous.Count>0:undo.Count>0;}}
        internal bool CanRedo {get {return Placing?next.Count>0:redo.Count>0;}}
        internal byte[] Pixels
        {
            get
            {
                if(Placing && needsStamp)
                {
                    byte[] pixels=Draft(pending.Base.Pixels);
                    Frame image=pending.Source;
                    Pose.Blit(pixels,Width,Height,image.Pixels,image.W,image.H,Wrap);
                    needsStamp=false;
                }
                return preview?scratch:frame.Pixels;
            }
        }
        internal BorderCanvas(PatternTile tile)
        {
            frame=tile==null?new Frame(1024,256,new byte[1024*256*4]):new Frame(tile.Width,tile.Height,tile.Rgba);
        }
        internal byte[] Original {get{return frame.Pixels;}}
        internal byte[] Draft(byte[] source)
        {
            if(scratch==null || scratch.Length!=source.Length) scratch=new byte[source.Length];
            Buffer.BlockCopy(source,0,scratch,0,source.Length);
            preview=true; Revision++;
            return scratch;
        }
        internal void Changed(){Revision++;}
        internal void CancelDraft(){preview=false;Revision++;}
        internal void Commit(bool amend)
        {
            if(!preview)return;
            Frame done=new Frame(Width,Height,scratch);
            scratch=null;
            Replace(done,amend);
        }
        private void Replace(Frame done,bool amend)
        {
            if(!amend || undo.Count==0)undo.Add(frame);
            redo.Clear();
            int bytes=0;
            for(int i=undo.Count-1;i>=0;i--)
            {
                bytes+=undo[i].Pixels.Length;
                if(bytes>64*1024*1024 || undo.Count-i>32){undo.RemoveRange(0,i+1);break;}
            }
            frame=done;preview=false;last=null;Revision++;
        }
        internal void Resize(int w,int h)
        {
            if(w<1 || h<1 || w>2048 || h>1024)throw new ArgumentException("Choose a canvas up to 2048 × 1024 pixels.");
            if(w==Width && h==Height)return;
            Replace(new Frame(w,h,BorderArtwork.Resize(frame.Pixels,Width,Height,w,h)),false);scratch=null;
        }
        internal void Clear(){Replace(new Frame(Width,Height,new byte[frame.Pixels.Length]),false);}
        internal void History(bool forward)
        {
            if(forward?!CanRedo:!CanUndo)return;
            if(Placing)
            {
                var a=forward?next:previous;var b=forward?previous:next;
                b.Add(Pose);Pose=a[a.Count-1];a.RemoveAt(a.Count-1);return;
            }
            var from=forward?redo:undo;var to=forward?undo:redo;
            to.Add(frame);frame=from[from.Count-1];from.RemoveAt(from.Count-1);
            preview=false;Revision++;
        }
        internal void RememberPose(BorderPlacement start)
        {
            if(start.Equals(Pose))return;
            previous.Add(start);if(previous.Count>64)previous.RemoveAt(0);next.Clear();
        }
        internal void ResetPose(bool fit)
        {
            BorderPlacement p=Pose;
            Pose=fit?BorderPlacement.Fit(pending.Source.W,pending.Source.H,Width,Height,1):pending.Initial;
            RememberPose(p);
        }
        private void Begin(Image image)
        {
            if(Placing)throw new InvalidOperationException("Place or cancel the current image first.");
            pending=image;previous.Clear();next.Clear();Pose=image.Pose;
        }
        internal void Import(byte[] rgba,int w,int h,string name)
        {
            if(w<1||h<1||rgba==null||rgba.Length!=w*h*4)throw new ArgumentException("Invalid image.");
            BorderPlacement pose=BorderPlacement.Fit(w,h,Width,Height,.8f);
            Begin(new Image {Source=new Frame(w,h,rgba),Base=frame,Name=name,Pose=pose,Initial=pose});
        }
        internal void Select(int x,int y,int w,int h,bool duplicate)
        {
            Frame under=duplicate?frame:new Frame(Width,Height,(byte[])frame.Pixels.Clone());
            byte[] selected=BorderPlacement.Cut(under.Pixels,Width,Height,x,y,w,h,Wrap,!duplicate);
            BorderPlacement p=new BorderPlacement {X=x+w*.5f,Y=y+h*.5f,W=w,H=h,Opacity=1,Locked=true};
            Begin(new Image{Source=new Frame(w,h,selected),Base=under,Name="Selection",Pose=p,Initial=p});
        }
        internal void Adjust()
        {
            if(!CanAdjust)return;
            Begin(new Image{Source=last.Source,Base=last.Base,Name=last.Name,Pose=last.Pose,Initial=last.Initial});
        }
        internal void EndImage(bool apply)
        {
            if(apply)
            {
                byte[] result=Pixels;
                if(result!=scratch)throw new InvalidOperationException("The image preview is unavailable.");
                Commit(false);last=pending;last.Result=frame;
            }
            pending=null;needsStamp=false;previous.Clear();next.Clear();CancelDraft();
        }

        // Keep file decoding separate from PatternTile.Decode. A large square
        // image is a valid source even though the final repeat must be shorter.
        internal void Load(string path)
        {
            if(new FileInfo(path).Length>64*1024*1024)throw new IOException("Choose a PNG or JPEG under 64 MB.");
            var t=new Texture2D(2,2,TextureFormat.RGBA32,false,true);
            try
            {
                t.hideFlags=HideFlags.HideAndDontSave;
                if(!t.LoadImage(File.ReadAllBytes(path),false))throw new IOException("Could not read the PNG or JPEG.");
                int w=t.width,h=t.height;
                if(w>4096 || h>4096)throw new IOException("Choose an image up to 4096 × 4096 pixels.");
                Color32[] pixels=t.GetPixels32();byte[] image=new byte[pixels.Length*4];
                for(int i=0;i<pixels.Length;i++)
                {
                    Color32 c=pixels[i];int k=i*4;
                    image[k]=c.r;image[k+1]=c.g;image[k+2]=c.b;image[k+3]=c.a;
                }
                Import(image,w,h,Path.GetFileName(path));
            }
            finally{UnityEngine.Object.Destroy(t);}
        }
        internal static string WritePng(string folder,string name,PatternTile tile)
        {
            byte[] png;
            var t=new Texture2D(tile.Width,tile.Height,TextureFormat.RGBA32,false,true);
            try
            {
                t.hideFlags=HideFlags.HideAndDontSave;t.LoadRawTextureData(tile.Rgba);t.Apply(false,false);
                png=t.EncodeToPNG();
                if(png==null||png.Length==0)throw new IOException("PNG encoding failed.");
            }
            finally{UnityEngine.Object.Destroy(t);}
            for(int n=1;;n++)
            {
                string path=Path.Combine(folder,name+(n==1?"":" ("+n+")")+".png");
                if(File.Exists(path))continue;
                using(var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    stream.Write(png,0,png.Length);
                return path;
            }
        }
    }
}
