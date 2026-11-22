using System;
using System.IO;

namespace ClothingFitPreview
{
    // Explicit user exports only. Stage every image before replacing any output,
    // and restore earlier files if a later member of a linked export fails.
    internal static class TexturePaintExportFiles
    {
        internal static void Write(string[] paths, byte[][] images)
        {
            if(paths==null||images==null||paths.Length==0||paths.Length!=images.Length)
                throw new ArgumentException("An export needs a matching path and image for every texture.");
            Write(paths,delegate(int index){return images[index];},delegate(int index){return File.Exists(paths[index]);});
        }

        internal static void Write(string[] paths, Func<int,byte[]> encode, Func<int,bool> checkDestination)
        {
            string[] full=new string[paths.Length],temporary=new string[paths.Length],backup=new string[paths.Length];
            bool[] existed=new bool[paths.Length],committed=new bool[paths.Length];
            for(int i=0;i<paths.Length;i++)
            {
                full[i]=Path.GetFullPath(paths[i]);
                for(int j=0;j<i;j++)if(string.Equals(full[i],full[j],StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("Linked textures cannot be exported to the same file.");
                string token=Guid.NewGuid().ToString("N");
                string folder=Path.GetDirectoryName(full[i]);
                temporary[i]=Path.Combine(folder,".cf-"+token+".tmp");
                backup[i]=Path.Combine(folder,".cf-"+token+".rollback");
            }
            bool complete=false,rollbackFailed=false;
            try
            {
                for(int i=0;i<full.Length;i++)
                    Stage(temporary[i],encode(i));
                for(int i=0;i<full.Length;i++)
                {
                    existed[i]=checkDestination(i);
                    if(existed[i])File.Replace(temporary[i],full[i],backup[i]);else File.Move(temporary[i],full[i]);
                    committed[i]=true;
                }
                complete=true;
            }
            catch(Exception original)
            {
                string retained="";
                for(int i=full.Length-1;i>=0;i--)
                {
                    if(!committed[i])continue;
                    try
                    {
                        if(existed[i])
                        {
                            if(File.Exists(full[i]))File.Replace(backup[i],full[i],null);else File.Move(backup[i],full[i]);
                        }
                        else if(File.Exists(full[i]))File.Delete(full[i]);
                    }
                    catch(Exception){rollbackFailed=true;if(File.Exists(backup[i]))retained+=" "+backup[i];}
                }
                if(rollbackFailed)throw new IOException("The linked export failed and could not restore every previous file. Recovery copies were kept:"+retained,original);
                throw;
            }
            finally
            {
                for(int i=0;i<full.Length;i++)
                {
                    // Never erase a recovery copy after a failed rollback.
                    if(File.Exists(temporary[i]))File.Delete(temporary[i]);
                    if((complete||!rollbackFailed)&&File.Exists(backup[i]))File.Delete(backup[i]);
                }
            }
        }

        private static void Stage(string path,byte[] image)
        {
            if(image==null||image.Length==0)throw new ArgumentException("An exported texture is empty.");
            using(var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write))
                stream.Write(image,0,image.Length);
        }
    }
}
