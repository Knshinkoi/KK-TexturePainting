using System;
using System.IO;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private const string ColorBrushSuffix = ".cf-color.png";
        private TextureBrushShape sessionMotif;
        private string sessionMotifName;
        private bool sessionMotifSaved;

        private static bool IsColorBrushFile(string path)
        { return path.EndsWith(ColorBrushSuffix,StringComparison.OrdinalIgnoreCase) || ReliefSuffixAt(path)>=0; }

        private static string BrushFileLabel(string path)
        {
            string name=Path.GetFileName(path);
            int relief=ReliefSuffixAt(name);
            if(relief>=0)return name.Substring(0,relief);
            return name.EndsWith(ColorBrushSuffix,StringComparison.OrdinalIgnoreCase) ? name.Substring(0,name.Length-ColorBrushSuffix.Length) : Path.GetFileNameWithoutExtension(name);
        }

        // By Claude (0.43.69): relief brushes made from normal maps end in
        // ".cf-relief-<s|u>-d<depth x 100>.png": s = up and down around the average (all-over
        // texture), u = raised from flat (single design); depth = the original relief height
        // in the source image's pixels, used by Relief pattern fill.
        private const string ReliefBrushMark = ".cf-relief-";
        private static string ReliefBrushSuffix(bool signed, float depthPixels)
        { return ReliefBrushMark+(signed?"s":"u")+"-d"+Mathf.Clamp(Mathf.RoundToInt(depthPixels*100f),1,99999999)+".png"; }
        private static int ReliefSuffixAt(string path)
        {
            if(path==null||!path.EndsWith(".png",StringComparison.OrdinalIgnoreCase))return -1;
            return path.LastIndexOf(ReliefBrushMark,StringComparison.OrdinalIgnoreCase);
        }
        internal static void ReadReliefBrushMarks(string path, TextureBrushShape shape)
        {
            if(shape==null||path==null)return;
            string name=Path.GetFileName(path);
            int at=ReliefSuffixAt(name);
            if(at>=0)
            {
                string rest=name.Substring(at+ReliefBrushMark.Length);           // "s-d279.png"
                shape.IsRelief=true; shape.SignedRelief=rest.StartsWith("s",StringComparison.OrdinalIgnoreCase);
                int d=rest.IndexOf("-d",StringComparison.OrdinalIgnoreCase),dot=rest.LastIndexOf('.');
                int hundredths;
                if(d>=0&&dot>d+2&&int.TryParse(rest.Substring(d+2,dot-d-2),out hundredths)&&hundredths>0)shape.ReliefDepth=hundredths/100f;
            }
            // 0.43.68 relief brushes: "<name> (relief).cf-color.png", raised from flat.
            else if(name.IndexOf(" (relief)",StringComparison.OrdinalIgnoreCase)>=0&&name.EndsWith(ColorBrushSuffix,StringComparison.OrdinalIgnoreCase))shape.IsRelief=true;
        }

        private static string MotifName(string name)
        {
            name=(name??"").Trim();
            foreach(char c in Path.GetInvalidFileNameChars())name=name.Replace(c,'_');
            if(name.Length>70)name=name.Substring(0,70);
            name=name.TrimEnd(' ','.');
            if(name.Length==0)name="Selection brush";
            // Windows device names remain reserved even before another extension.
            string first=name.Split('.')[0].TrimEnd().ToUpperInvariant();
            if(first=="CON"||first=="PRN"||first=="AUX"||first=="NUL"||first=="CONOUT$"||first=="CONIN$"||
                (first.Length==4 && (first.StartsWith("COM",StringComparison.Ordinal)||first.StartsWith("LPT",StringComparison.Ordinal)) &&
                "0123456789¹²³".IndexOf(first[3])>=0))
                name="_"+name;
            if(name.EndsWith(".cf-color",StringComparison.OrdinalIgnoreCase))name+="_";
            return name;
        }

        private void UseMotifBrush(MotifBrushImage image,string name)
        {
            if(document==null||Busy||gesture)throw new InvalidOperationException("Finish the current paint operation before using this brush.");
            var shape=new TextureBrushShape(image.Size,image.Size,image.Pixels,image.OriginalColors);
            string label=MotifName(name);
            InstallBrushShape(shape,label);
            sessionMotif=shape; sessionMotifName=label; sessionMotifSaved=image.SavedInLibrary;
            brushAspect=1f; brushList=false; tool=0;
            document.ColorSelectionEnabled=false;
            if(document.Companion!=null)document.Companion.ColorSelectionEnabled=false;
            Message("Brush ready: "+label+". Paint anywhere your face selection allows. Your color selection is kept.");
        }

        private string SaveMotifBrush(MotifBrushImage image,string name)
        {
            string path=WriteMotifBrush(image.Size,image.Pixels,image.OriginalColors,name);
            image.SavedInLibrary=true;
            return path;
        }

        private void SaveEquippedMotif()
        {
            if(sessionMotif==null || brushShape!=sessionMotif)return;
            byte[] pixels=sessionMotif.ColorRgba;
            if(pixels==null)
            {
                pixels=new byte[sessionMotif.Coverage.Length*4];
                for(int i=0;i<sessionMotif.Coverage.Length;i++)pixels[i*4+3]=sessionMotif.Coverage[i];
            }
            string path=WriteBrushImage(sessionMotif.Width,sessionMotif.Height,pixels,sessionMotif.HasColors,sessionMotifName,null);
            sessionMotifSaved=true;RefreshBrushFiles();
            Message("Brush saved: "+path);
        }

        private static string WriteMotifBrush(int size,byte[] pixels,bool originalColors,string name)
        { return WriteBrushImage(size,size,pixels,originalColors,name,null); }

        // By Claude (0.43.68): any width and height (relief brushes from normal maps).
        private static string WriteBrushImage(int width,int height,byte[] pixels,bool originalColors,string name,string extension)
        {
            byte[] png;
            var texture=new Texture2D(width,height,TextureFormat.RGBA32,false,true);
            try
            {
                texture.hideFlags=HideFlags.HideAndDontSave;
                texture.LoadRawTextureData(pixels); texture.Apply(false,false);
                png=texture.EncodeToPNG();
                TextureBrushShape.ValidatePng(png);
            }
            finally{UnityEngine.Object.Destroy(texture);}
            string folder=PluginOutputPaths.PaintingBrushes;
            Directory.CreateDirectory(folder);
            string baseName=MotifName(name);
            string ext=extension??(originalColors?ColorBrushSuffix:".png");
            string temporary=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
            try
            {
                using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    stream.Write(png,0,png.Length);
                for(int copy=1;;copy++)
                {
                    string path=Path.Combine(folder,baseName+(copy==1?"":" ("+copy+")")+ext);
                    if(File.Exists(path))continue;
                    try{File.Move(temporary,path);}
                    catch(IOException){if(File.Exists(path))continue;throw;}
                    return path;
                }
            }
            finally{if(File.Exists(temporary))File.Delete(temporary);}
        }
    }
}
