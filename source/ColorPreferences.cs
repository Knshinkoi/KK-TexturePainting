using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx.Configuration;
using UnityEngine;

namespace ClothingFitPreview
{
    // These are small user preferences, never geometry or debug snapshots.
    // Defer disk writes until a color drag finishes instead of saving per pixel.
    internal static class ColorPreferences
    {
        private static ConfigFile config;
        private static readonly Dictionary<string,ConfigEntry<string>> entries=new Dictionary<string,ConfigEntry<string>>();
        private static readonly Dictionary<string,Color> values=new Dictionary<string,Color>();
        private static bool dirty;
        private static int changedAt;
        internal static void Initialize(ConfigFile file){config=file;entries.Clear();values.Clear();dirty=false;}
        internal static Color Get(string id,Color fallback)
        {
            Color value;if(values.TryGetValue(id,out value))return value;
            value=fallback;
            if(config!=null)
            {
                bool automatic=config.SaveOnConfigSet;
                try
                {
                    config.SaveOnConfigSet=false;
                    ConfigEntry<string> entry=config.Bind("Colors",id,Encode(fallback),"Remembered color (red, green, blue, alpha). Change it using the Texture Painting color picker.");
                    entries[id]=entry;Color loaded;if(TryDecode(entry.Value,out loaded))value=loaded;
                }
                finally{config.SaveOnConfigSet=automatic;}
            }
            values[id]=value;return value;
        }
        internal static void Set(string id,Color color)
        {
            bool known=values.ContainsKey(id);Color previous=Get(id,color);if(known&&previous==color)return;
            values[id]=color;
            ConfigEntry<string> entry;
            if(config!=null&&entries.TryGetValue(id,out entry))
            {
                bool automatic=config.SaveOnConfigSet;
                try{config.SaveOnConfigSet=false;entry.Value=Encode(color);}
                finally{config.SaveOnConfigSet=automatic;}
                dirty=true;changedAt=Environment.TickCount;
            }
        }
        internal static void Tick()
        {if(dirty&&unchecked(Environment.TickCount-changedAt)>=400&&!Input.GetMouseButton(0))Flush();}
        internal static void Flush()
        {if(!dirty||config==null)return;config.Save();dirty=false;}
        internal static string Encode(Color color)
        {return color.r.ToString("R",CultureInfo.InvariantCulture)+","+color.g.ToString("R",CultureInfo.InvariantCulture)+","+color.b.ToString("R",CultureInfo.InvariantCulture)+","+color.a.ToString("R",CultureInfo.InvariantCulture);}
        internal static bool TryDecode(string text,out Color color)
        {
            color=Color.white;if(string.IsNullOrEmpty(text))return false;
            string[] parts=text.Split(',');if(parts.Length!=4)return false;
            var c=new float[4];
            for(int i=0;i<4;i++)if(!float.TryParse(parts[i],NumberStyles.Float,CultureInfo.InvariantCulture,out c[i])||float.IsNaN(c[i])||float.IsInfinity(c[i])||c[i]<0||c[i]>1)return false;
            color=new Color(c[0],c[1],c[2],c[3]);return true;
        }
    }
}
