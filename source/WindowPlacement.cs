using System;
using UnityEngine;

namespace ClothingFitPreview
{
    internal static class WindowPlacement
    {
        internal static Rect Clamp(Rect value,float screenWidth,float screenHeight,bool minimized)
        { return ClampWithMargin(value,screenWidth,screenHeight,minimized,10,screenHeight); }

        internal static Rect ClampWithMargin(Rect value,float screenWidth,float screenHeight,bool minimized,float margin,float minimumHeightScreen)
        {
            float width=Math.Max(160,screenWidth),height=Math.Max(28,screenHeight);
            float maxWidth=Math.Max(160,width-margin),maxHeight=Math.Max(28,height-margin);
            value.width=Mathf.Clamp(value.width,Math.Min(minimized?220:430,maxWidth),maxWidth);
            float minimumHeight=Math.Min(660,Math.Max(28,minimumHeightScreen)*.60f);
            value.height=Mathf.Clamp(value.height,Math.Min(minimized?28:minimumHeight,maxHeight),maxHeight);
            // Full windows may move aside; retain a useful title-bar segment.
            // The compact restore/cancel strip stays entirely on screen.
            value.x=minimized?Mathf.Clamp(value.x,0,Math.Max(0,width-value.width)):
                Mathf.Clamp(value.x,160-value.width,Math.Max(0,width-160));
            value.y=Mathf.Clamp(value.y,0,Math.Max(0,height-(minimized?value.height:24)));
            return value;
        }

        internal static string Progress(string message,bool busy,float seconds)
        {
            if(!busy)return message;
            const string prefix="Checking final-body clearance ";
            string text=message.StartsWith(prefix,StringComparison.Ordinal)?
                "Checking clothing clearance - pass "+message.Substring(prefix.Length).Replace(" / "," of up to "):message;
            int dots=1+((int)Math.Max(0,seconds*2)%3);
            return text.TrimEnd('.', ' ')+new string('.',dots);
        }
    }
}
