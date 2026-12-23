using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;
namespace ClothingFitPreview
{
    internal static partial class TexturePaintGpuNative
    {
        internal const uint FlatCanvasFlag = 256u;
        internal const uint LiningFlag = 4194304u, LiningSharesPrimaryFlag = 8388608u;
        internal static bool SupportsLining { get; private set; }
        internal const uint StableRoundFlag = 524288u;
        internal static bool SupportsStableRound { get; private set; }
        // By Claude (0.50.77): helper 2026-11-25a (stroke quality 14): layer hue in LayerInfo.visible
        // bits 16-31 and Lock transparency (Flags 1048576).
        internal static bool SupportsHeal { get; private set; }
        internal static bool SupportsCloneLayerAndHealBlend { get; private set; }
        internal const uint HealFlag = 16777216u;
        internal static bool SupportsClone { get; private set; }
        internal static bool SupportsLayerHue { get; private set; }
        internal static bool SupportsLinearSkinBlend { get; private set; }
        private static IdCall beginSkinStroke;
        internal static bool SupportsSkinStrokeSeams { get { return beginSkinStroke != null; } }
        internal static bool SupportsLayerMasks { get; private set; } // By Claude (0.50.109): stroke quality 20
        internal const uint CloneFlag = 2097152u;
        internal const uint LockTransparencyFlag = 1048576u;
        internal const uint SurfaceDistanceFlag = 4096u;
        internal const uint DistanceRoundFlag = 8192u, FlexibleImageFlag = 16384u;
        [StructLayout(LayoutKind.Sequential,Pack=4)]
        internal struct Triangle
        {
            internal Vector2 Ua,Ub,Uc,Pa,Pb,Pc;
            internal int X0,Y0,X1,Y1;
            internal float Det,ShapeLod,Pad0,Pad1;
            internal Vector3 A,B,C,Pad2;
        }
        [StructLayout(LayoutKind.Sequential,Pack=4)]
        internal struct SurfaceTriangle { internal Vector3 A,B,C; internal Vector2 Ua,Ub,Uc; internal uint Selected; }
        [StructLayout(LayoutKind.Sequential,Pack=4)]
        internal struct AlphaFace { internal Vector2 A,B,C; internal int Map; }
        [StructLayout(LayoutKind.Sequential,Pack=4)]
        internal struct AlphaMap { internal int Offset,Width,Height,Flags; internal float Cutoff; }
        [StructLayout(LayoutKind.Sequential,Pack=4)]
        internal struct Parameters
        {
            internal uint Width,Height,TriangleCount,Channels;
            internal float Radius,Flow,Opacity,Softness;
            internal uint PackedColor,Mode,Flags,JobCount;
            internal Vector3 Hit; internal float VisibilityTolerance;
            internal Vector3 Normal; internal float DepthLimit;
            internal Vector3 View; internal float SmearTolerance;
            internal Vector3 SmearDelta; internal float Reserved;
            internal Vector3 BrushRight; internal float Reserved2;
            internal Vector3 BrushUp; internal float Reserved3;
        }
        [StructLayout(LayoutKind.Sequential,Pack=4)]
        internal struct StatusInfo
        {
            internal int Ready,StrokeOpen,PendingCount,CompletedSequence,Failed,ProcessedDabs,ReadbackSequence,ChangedTiles;
            internal double LastSubmitMs;
            internal ulong GpuBytes;
        }
        private const string Dll="TexturePaintingGpu.dll";
        // The extra flag asks the helper for a channel at the working texture's dimensions.
        internal const int ModelInspectionFlag = 8;
        private static PointerCall modelInspection;
        internal static bool SupportsModelInspection { get { return modelInspection != null; } }
        internal static IntPtr ModelInspectionPreview(int id) { return modelInspection(id); }
        private static PairCall setGuideVisibility;
        private static PointerCall guideVisibilityTexture;
        internal static bool SupportsGuideVisibility { get { return setGuideVisibility != null; } }
        internal static int SetGuideVisibility(int id, bool enabled) { return setGuideVisibility(id, enabled ? 1 : 0); }
        internal static IntPtr GuideVisibilityTexture(int id) { return guideVisibilityTexture(id); }
        // By Claude (0.50.237): new layer settings (opacity, hue, saturation, brightness, contrast) for the
        // layers of the last Reset, without re-sending their pixels, so a layer slider recomposes the whole
        // GPU preview at once. Older helpers lack it and keep the old update.
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int LayerSettingsCall(int id,IntPtr layers,int count);
        private static LayerSettingsCall setLayerSettings;
        internal static bool SupportsLayerSettings { get { return setLayerSettings != null; } }
        internal static int SetLayerSettings(int id, TexturePaintDocument.GpuLayerInfo[] layers)
        { using (var pinned = new Pin(layers)) return setLayerSettings(id, pinned.Pointer, layers.Length); }
        private static IntPtr loaded;
        private static Bindings bindings;
        private static int multiMeshVersion;
        internal static bool SupportsMultiMesh { get { return multiMeshVersion >= 1; } }
        internal static bool SupportsSurfaceDistance { get; private set; }
        internal static bool SupportsCoverageWrap { get; private set; }
        // Version 5 keeps unrelated occluders active for a connected multi-mesh wrap.
        internal static bool SupportsMultiMeshWrap { get { return multiMeshVersion >= 5; } }
        internal static bool SupportsBodyContact { get { return multiMeshVersion >= 2; } }
        // By Claude (0.41.9): helper accepts negative alpha map indices for solid faces.
        internal static bool SupportsSolidAlphaFaces { get { return multiMeshVersion >= 3; } }
        internal static bool SupportsAlphaGeometry { get; private set; }
        // By Claude (0.43.34): helper 2026-11-14b. Flag 32768 = smooth round brush
        // edge; flag 65536 = Raise/Recess keeps each texel's highest bump.
        internal const uint SmoothEdgeFlag = 32768u, HighestBumpFlag = 65536u;
        internal static bool SupportsStrokeQuality { get; private set; }
        // By Claude (0.43.36): helper 2026-11-14c. Flag 131072 = the single-mesh scene
        // carries other meshes as blocker-only faces (uc.x < -1e29).
        internal const uint ForeignBlockersFlag = 131072u;
        // By Claude (0.43.56): helper 2026-11-15d. Blur = dab mode 4 (Reserved = amount);
        // this flag limits its neighbours to the uploaded surface mask.
        internal const uint BlurMaskFlag = 262144u;
        internal static bool SupportsForeignBlockers { get; private set; }
        // By Claude (0.48.0): helper 2026-11-18a (stroke quality 10) runs Brush selection on the GPU.
        internal static bool SupportsGpuSelection { get; private set; }
        internal static bool SupportsMultiSelection { get; private set; }
        // By Claude (0.48.1): helper 2026-11-18b (stroke quality 11) also draws the selection's picture.
        internal static bool SupportsGpuSelectionPicture { get; private set; }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int LookCall(int id,int style,uint outline,uint fill,int fillAlpha,int tintAlpha,int period,int gridLine);
        private static LookCall selectionLook; private static PointerCall selectionTexture;
        internal static int SetSelectionLook(int id,int style,uint outline,uint fill,int fillAlpha,int tintAlpha,int period,int gridLine)
        { if(selectionLook==null)selectionLook=Bind<LookCall>("CFMP_SetSelectionLook"); return selectionLook(id,style,outline,fill,fillAlpha,tintAlpha,period,gridLine); }
        internal static IntPtr SelectionTexture(int id){if(selectionTexture==null)selectionTexture=Bind<PointerCall>("CFMP_GetSelectionTexture");return selectionTexture(id);}
        // By Claude (0.49.5): helper 2026-11-18c (stroke quality 12): the picture knows which pixels the mesh covers.
        internal static bool SupportsSelectionPictureMask { get; private set; }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int MaskedLookCall(int id,int style,uint outline,uint fill,int fillAlpha,int tintAlpha,int period,int gridLine,int useTexelMask);
        private static MaskedLookCall maskedLook;
        internal static int SetSelectionLookMasked(int id,int style,uint outline,uint fill,int fillAlpha,int tintAlpha,int period,int gridLine,bool useTexelMask)
        { if(maskedLook==null)maskedLook=Bind<MaskedLookCall>("CFMP_SetSelectionLookMasked"); return maskedLook(id,style,outline,fill,fillAlpha,tintAlpha,period,gridLine,useTexelMask?1:0); }
        private static BufferCall selectionTarget, copySelection; private static DabCall selectDab; private static IdCall requestSelection, selectionSequence;
        internal static int SetSelectionTarget(int id,uint[] words)
        {
            if(selectionTarget==null)selectionTarget=Bind<BufferCall>("CFMP_SetSelectionTarget");
            using(var p=new Pin(words))return selectionTarget(id,p.Pointer,words==null?0:words.Length);
        }
        internal static int SelectDab(int id,Triangle[] triangles,int count,ref Parameters parameters)
        {
            if(triangles==null||count<1||count>triangles.Length)throw new ArgumentException("Invalid selection dab.");
            if(selectDab==null)selectDab=Bind<DabCall>("CFMP_SelectDab");
            using(var p=new Pin(triangles))return selectDab(id,p.Pointer,count,ref parameters);
        }
        internal static int RequestSelection(int id){if(requestSelection==null)requestSelection=Bind<IdCall>("CFMP_RequestSelection");return requestSelection(id);}
        internal static int SelectionSequence(int id){if(selectionSequence==null)selectionSequence=Bind<IdCall>("CFMP_GetSelectionSequence");return selectionSequence(id);}
        internal static int CopySelection(int id,uint[] words)
        {
            if(copySelection==null)copySelection=Bind<BufferCall>("CFMP_CopySelection");
            using(var p=new Pin(words))return copySelection(id,p.Pointer,words.Length);
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] private static extern IntPtr LoadLibraryExW(string path,IntPtr reserved,uint flags);
        [DllImport("kernel32.dll",CharSet=CharSet.Ansi,ExactSpelling=true,SetLastError=true)] private static extern IntPtr GetProcAddress(IntPtr module,string name);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int CreateCall(IntPtr anchor,int width,int height,int srgb);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int IdCall(int id);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int VersionCall();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int PairCall(int id,int stroke);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int BufferCall(int id,IntPtr bytes,int count);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int AlphaGeometryCall(int id,IntPtr scene,int count,IntPtr faces,IntPtr maps,int mapCount,IntPtr coverage,int byteCount);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int ShapeCall(int id,IntPtr bytes,int width,int height);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int ResetCall(int id,IntPtr original,int bytes,IntPtr layers,int count,int active,IntPtr indices,int indexCount,IntPtr tiles,int tileBytes);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DabCall(int id,IntPtr triangles,int count,ref Parameters parameters);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr PointerCall(int id);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr EventCall();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void StatusCall(int id,out StatusInfo status);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int CopyCall(int id,IntPtr keys,int capacity,IntPtr bytes,int byteCapacity);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SeamMapCall(int id,IntPtr pairs,int count,int layerPriority);
        private sealed class Bindings
        {
            internal CreateCall Create; internal ResetCall Reset; internal IdCall Begin,Release;
            internal PairCall AcknowledgeRelease;
            internal SeamMapCall PrioritySeams;
            internal PairCall Commit,Cancel,CancellationResult,InspectionMode; internal BufferCall Geometry,Seams,TransparencyBase,PixelSelection,Error;
            internal AlphaGeometryCall AlphaGeometry;
            internal ShapeCall Shape, ColorShape;internal DabCall Dab;internal EventCall Event;
            internal PointerCall Preview,Transparency,Inspection;internal StatusCall Status;internal CopyCall Copy;
        }
        internal static T Bind<T>(string name) where T:class
        { IntPtr address=GetProcAddress(loaded,name);if(address==IntPtr.Zero)throw new InvalidOperationException("The GPU helper is missing "+name+". Install both Texture Painting files from the same build.");return (T)(object)Marshal.GetDelegateForFunctionPointer(address,typeof(T)); }
        private static Bindings Api {get{if(bindings==null)throw new InvalidOperationException("The GPU paint helper has not been loaded.");return bindings;}}
        // By Claude (0.50.277): the brush's fade curve, used by every mark sent after it.
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int FalloffCall([In] float[] weights, int count);
        private static FalloffCall setFalloff;
        internal static bool FalloffOutdated { get { return bindings != null && setFalloff == null; } }
        internal static void SendFalloff()
        {
            if (setFalloff == null) return;
            BrushFalloff curve = BrushFalloff.Active;
            if (setFalloff(curve.IsSmooth ? null : curve.Table, curve.IsSmooth ? 0 : curve.Table.Length) != 1)
                throw new InvalidOperationException("The GPU helper did not accept the brush falloff.");
        }
        internal static void Load()
        {
            if(bindings!=null)return;
            if(IntPtr.Size!=8)throw new InvalidOperationException("GPU texture painting requires the 64-bit game.");
            string path=Path.Combine(Path.GetDirectoryName(typeof(TexturePaintGpuNative).Assembly.Location),Dll);
            if(!File.Exists(path))throw new FileNotFoundException("The Texture Painting GPU helper is missing.",path);
            if(loaded==IntPtr.Zero)loaded=LoadLibraryExW(path,IntPtr.Zero,8);
            if(loaded==IntPtr.Zero)throw new InvalidOperationException("Windows could not load the Texture Painting GPU helper (error "+Marshal.GetLastWin32Error()+").");
            if(Marshal.SizeOf(typeof(Triangle))!=128||Marshal.SizeOf(typeof(SurfaceTriangle))!=64||Marshal.SizeOf(typeof(Parameters))!=144||Marshal.SizeOf(typeof(StatusInfo))!=48||
                Marshal.SizeOf(typeof(AlphaFace))!=28||Marshal.SizeOf(typeof(AlphaMap))!=20)
                throw new InvalidOperationException("GPU bridge layout does not match the installed helper.");
            if(Bind<VersionCall>("CFMP_GetAbiVersion")()!=0x00220006)
                throw new InvalidOperationException("The Texture Painting files are from different builds. Install both plugin files from the same build.");
            multiMeshVersion=GetProcAddress(loaded,"CFMP_GetMultiMeshVersion")!=IntPtr.Zero
                ? Bind<VersionCall>("CFMP_GetMultiMeshVersion")() : 0;
            SupportsGroupedSmear = GetProcAddress(loaded,"CFMP_GetGroupedSmearVersion") != IntPtr.Zero &&
                Bind<VersionCall>("CFMP_GetGroupedSmearVersion")() == 1 &&
                GetProcAddress(loaded,"CFMP_GroupedSmearDab") != IntPtr.Zero;
            if (SupportsGroupedSmear)
            {
                if (Marshal.SizeOf(typeof(GroupedSmearGroup)) != 24 || Marshal.SizeOf(typeof(GroupedSmearTap)) != 24)
                    throw new InvalidOperationException("The grouped Smear packet has an incompatible layout.");
                groupedSmear = Bind<GroupedSmearCall>("CFMP_GroupedSmearDab");
            }
            LoadSmearLookup();
            LoadBrushBox();
            setFalloff = GetProcAddress(loaded, "CFMP_SetFalloff") != IntPtr.Zero ? Bind<FalloffCall>("CFMP_SetFalloff") : null; // By Claude (0.50.277)
            SendFalloff();
            if (GetProcAddress(loaded, "CFMP_GetModelInspectionTexture") != IntPtr.Zero)
                modelInspection = Bind<PointerCall>("CFMP_GetModelInspectionTexture");
            if (GetProcAddress(loaded, "CFMP_SetGuideVisibility") != IntPtr.Zero &&
                GetProcAddress(loaded, "CFMP_GetGuideVisibilityTexture") != IntPtr.Zero)
            {
                setGuideVisibility = Bind<PairCall>("CFMP_SetGuideVisibility");
                guideVisibilityTexture = Bind<PointerCall>("CFMP_GetGuideVisibilityTexture");
            }
            setLayerSettings = GetProcAddress(loaded, "CFMP_SetLayerInfo") != IntPtr.Zero ? Bind<LayerSettingsCall>("CFMP_SetLayerInfo") : null; // By Claude (0.50.237)
            SupportsAlphaGeometry=GetProcAddress(loaded,"CFMP_SetAlphaGeometry")!=IntPtr.Zero;
            int strokeQuality=GetProcAddress(loaded,"CFMP_GetStrokeQualityVersion")!=IntPtr.Zero ? Bind<VersionCall>("CFMP_GetStrokeQualityVersion")() : 0;
            SupportsStrokeQuality=strokeQuality>=1;
            SupportsStableRound=strokeQuality>=13;
            SupportsHeal=strokeQuality>=18;
            SupportsCloneLayerAndHealBlend=strokeQuality>=19;
            SupportsLining=strokeQuality>=17;
            SupportsLayerHue=strokeQuality>=14;
            beginSkinStroke = GetProcAddress(loaded,"CFMP_BeginSkinStroke") != IntPtr.Zero ? Bind<IdCall>("CFMP_BeginSkinStroke") : null;
            SupportsLinearSkinBlend = GetProcAddress(loaded, "CFMP_GetLinearSkinBlendVersion") != IntPtr.Zero &&
                Bind<VersionCall>("CFMP_GetLinearSkinBlendVersion")() >= 1;
            SupportsLayerMasks=strokeQuality>=20;
            SupportsClone=strokeQuality>=16 && GetProcAddress(loaded,"CFMP_SetCloneSource")!=IntPtr.Zero;
            SupportsForeignBlockers=strokeQuality>=2;
            SupportsRefit=strokeQuality>=3 && GetProcAddress(loaded,"CFMP_RefitGeometry")!=IntPtr.Zero;
            SupportsAlphaRefit=strokeQuality>=4 && GetProcAddress(loaded,"CFMP_RefitAlphaGeometry")!=IntPtr.Zero; // By Claude (0.43.45)
            SupportsGpuBlur=strokeQuality>=6 && GetProcAddress(loaded,"CFMP_SetTexelMask")!=IntPtr.Zero; // By Claude (0.43.56)
            SupportsSignedRelief=strokeQuality>=7; // By Claude (0.43.69): helper 2026-11-16a
            SupportsLayerAdjustments=strokeQuality>=8; // By Claude (0.43.71): helper 2026-11-16b
            SupportsBlendModes=strokeQuality>=9;
            SupportsGpuSelection=strokeQuality>=10 && GetProcAddress(loaded,"CFMP_SelectDab")!=IntPtr.Zero; // By Claude (0.48.0): helper 2026-11-18a
            SupportsMultiSelection=SupportsGpuSelection && GetProcAddress(loaded,"CFMP_GetMultiSelectionVersion")!=IntPtr.Zero &&
                Bind<VersionCall>("CFMP_GetMultiSelectionVersion")()>=1;
            SupportsGpuSelectionPicture=SupportsGpuSelection && strokeQuality>=11 && GetProcAddress(loaded,"CFMP_SetSelectionLook")!=IntPtr.Zero; // By Claude (0.48.1): helper 2026-11-18b
            SupportsSelectionPictureMask=SupportsGpuSelectionPicture && strokeQuality>=12 && GetProcAddress(loaded,"CFMP_SetSelectionLookMasked")!=IntPtr.Zero && GetProcAddress(loaded,"CFMP_SetTexelMask")!=IntPtr.Zero; // By Claude (0.49.5) // By Claude (0.43.95): helper 2026-11-17a (older helpers show blend modes as Normal on the GPU preview)
            SupportsSurfaceDistance=GetProcAddress(loaded,"CFMP_GetSurfaceWrapVersion")!=IntPtr.Zero &&
                Bind<VersionCall>("CFMP_GetSurfaceWrapVersion")()>=1;
            SupportsCoverageWrap=GetProcAddress(loaded,"CFMP_GetSurfaceWrapVersion")!=IntPtr.Zero &&
                Bind<VersionCall>("CFMP_GetSurfaceWrapVersion")()>=2;
            bindings=new Bindings {PrioritySeams=GetProcAddress(loaded,"CFMP_SetSeamMapWithLayerPriority")!=IntPtr.Zero ? Bind<SeamMapCall>("CFMP_SetSeamMapWithLayerPriority") : null,AcknowledgeRelease=GetProcAddress(loaded,"CFMP_AcknowledgeRelease")!=IntPtr.Zero ? Bind<PairCall>("CFMP_AcknowledgeRelease") : null,Create=Bind<CreateCall>("CFMP_Create"),Reset=Bind<ResetCall>("CFMP_Reset"),Geometry=Bind<BufferCall>("CFMP_SetGeometry"),PixelSelection=Bind<BufferCall>("CFMP_SetPixelSelection"),Shape=Bind<ShapeCall>("CFMP_SetShape"),ColorShape=Bind<ShapeCall>("CFMP_SetColorShape"),Seams=Bind<BufferCall>("CFMP_SetSeamMap"),TransparencyBase=Bind<BufferCall>("CFMP_SetTransparencyBase"),Begin=Bind<IdCall>("CFMP_BeginStroke"),Dab=Bind<DabCall>("CFMP_Dab"),Commit=Bind<PairCall>("CFMP_CommitStroke"),Cancel=Bind<PairCall>("CFMP_CancelStroke"),CancellationResult=Bind<PairCall>("CFMP_GetCancellationResult"),Release=Bind<IdCall>("CFMP_Release"),Event=Bind<EventCall>("CFMP_GetRenderEventFunc"),InspectionMode=Bind<PairCall>("CFMP_SetInspectionMode"),Inspection=Bind<PointerCall>("CFMP_GetInspectionTexture"),Preview=Bind<PointerCall>("CFMP_GetPreviewTexture"),Transparency=Bind<PointerCall>("CFMP_GetTransparencyTexture"),Status=Bind<StatusCall>("CFMP_GetStatus"),Copy=Bind<CopyCall>("CFMP_CopyChangedTiles"),Error=Bind<BufferCall>("CFMP_GetError")};
        }
        internal sealed class Pin:IDisposable
        {
            private GCHandle handle; internal readonly IntPtr Pointer;
            internal Pin(Array value){if(value!=null&&value.Length!=0){handle=GCHandle.Alloc(value,GCHandleType.Pinned);Pointer=handle.AddrOfPinnedObject();}}
            public void Dispose(){if(handle.IsAllocated)handle.Free();}
        }
        internal static int Create(IntPtr anchor,int width,int height,bool srgb){return Api.Create(anchor,width,height,srgb?1:0);}
        internal static int Reset(int id,TexturePaintDocument.GpuSnapshot snapshot)
        {
            using(var original=new Pin(snapshot.Original))using(var layers=new Pin(snapshot.Layers))using(var indices=new Pin(snapshot.TileIndices))using(var tiles=new Pin(snapshot.TileBytes))
                return Api.Reset(id,original.Pointer,snapshot.Original.Length,layers.Pointer,snapshot.Layers.Length,snapshot.ActiveLayer,indices.Pointer,snapshot.TileIndices.Length,tiles.Pointer,snapshot.TileBytes.Length);
        }
        internal static int SetGeometry(int id,SurfaceTriangle[] triangles){using(var p=new Pin(triangles))return Api.Geometry(id,p.Pointer,triangles.Length);}
        // By Claude (0.43.42): helper 2026-11-15a. Same faces in the same order as the
        // last geometry upload, new positions: the helper refits instead of rebuilding.
        internal static bool SupportsRefit { get; private set; }
        private static BufferCall refitGeometry;
        internal static int RefitGeometry(int id,SurfaceTriangle[] triangles)
        {
            if(!SupportsRefit)throw new NotSupportedException("The installed GPU helper cannot refit geometry.");
            if(refitGeometry==null)refitGeometry=Bind<BufferCall>("CFMP_RefitGeometry");
            using(var p=new Pin(triangles))return refitGeometry(id,p.Pointer,triangles.Length);
        }
        // By Claude (0.43.45): helper 2026-11-15b. Refit plus new alpha faces and maps for
        // the same faces (an alpha mask changed, for example a moved texture offset).
        // A null coverage keeps the coverage bytes the helper already holds.
        internal static bool SupportsAlphaRefit { get; private set; }
        private static AlphaGeometryCall refitAlphaGeometry;
        internal static int RefitAlphaGeometry(int id,SurfaceTriangle[] scene,AlphaFace[] faces,AlphaMap[] maps,byte[] coverage)
        {
            if(!SupportsAlphaRefit)throw new NotSupportedException("The installed GPU helper cannot refit alpha-mask geometry.");
            if(scene==null||faces==null||scene.Length!=faces.Length||maps==null)throw new ArgumentException("Invalid alpha-mask scene.");
            if(refitAlphaGeometry==null)refitAlphaGeometry=Bind<AlphaGeometryCall>("CFMP_RefitAlphaGeometry");
            using(var s=new Pin(scene))using(var f=new Pin(faces))using(var m=new Pin(maps))using(var c=new Pin(coverage))
                return refitAlphaGeometry(id,s.Pointer,scene.Length,f.Pointer,m.Pointer,maps.Length,c.Pointer,coverage==null?0:coverage.Length);
        }
        internal static int SetAlphaGeometry(int id,SurfaceTriangle[] scene,AlphaFace[] faces,AlphaMap[] maps,byte[] coverage)
        {
            if(!SupportsAlphaGeometry)throw new NotSupportedException("The installed GPU helper does not support alpha-mask cutouts.");
            if(scene==null||faces==null||scene.Length!=faces.Length||maps==null||coverage==null)throw new ArgumentException("Invalid alpha-mask scene.");
            if(Api.AlphaGeometry==null)Api.AlphaGeometry=Bind<AlphaGeometryCall>("CFMP_SetAlphaGeometry");
            using(var s=new Pin(scene))using(var f=new Pin(faces))using(var m=new Pin(maps))using(var c=new Pin(coverage))
                return Api.AlphaGeometry(id,s.Pointer,scene.Length,f.Pointer,m.Pointer,maps.Length,c.Pointer,coverage.Length);
        }
        internal static int SetShape(int id,byte[] coverage,int width,int height){using(var p=new Pin(coverage))return Api.Shape(id,p.Pointer,width,height);}
        internal static int SetColorShape(int id,byte[] rgba,int width,int height)
        {
            if(rgba==null || width<1 || width>2048 || height<1 || height>2048 || rgba.Length!=width*height*4)
                throw new ArgumentException("Invalid color brush dimensions.");
            using(var p=new Pin(rgba))return Api.ColorShape(id,p.Pointer,width,height);
        }
        internal static int SetSeams(int id,uint[] pairs){return SetSeams(id,pairs,false);}
        internal static int SetSeams(int id,uint[] pairs,bool layerPriority)
        {
            var api=Api;
            int count=pairs==null?0:pairs.Length/2;
            if(count>0 && layerPriority && api.PrioritySeams==null) throw new NotSupportedException("Install the GPU helper supplied with Texture Painting to preview layered UV edges.");
            using(var p=new Pin(pairs))
                return api.PrioritySeams!=null ? api.PrioritySeams(id,p.Pointer,count,layerPriority?1:0) : api.Seams(id,p.Pointer,count);
        }
        internal static int SetPixelSelection(int id,byte[] mask){using(var pin=new Pin(mask))return Api.PixelSelection(id,pin.Pointer,mask==null?0:mask.Length);}
        internal static bool SupportsGpuBlur { get; private set; }
        internal static bool SupportsGroupedSmear { get; private set; }
        [StructLayout(LayoutKind.Sequential, Pack=4)]
        internal struct GroupedSmearGroup
        {
            internal int Destination, Source, First, Count, Channels, LockTransparency;
        }
        [StructLayout(LayoutKind.Sequential, Pack=4)]
        internal struct GroupedSmearTap
        {
            internal uint DestinationPixel;
            internal float SourceX, SourceY, Strength;
            internal uint ValidTaps, Repeat;
        }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int GroupedSmearCall(IntPtr contexts, int contextCount, IntPtr groups, int groupCount, IntPtr taps, int tapCount);
        private static GroupedSmearCall groupedSmear;
        internal static int GroupedSmearDab(int[] contexts, GroupedSmearGroup[] groups, int groupCount, GroupedSmearTap[] taps, int tapCount)
        {
            if (!SupportsGroupedSmear) throw new NotSupportedException("This GPU helper cannot smear across checked meshes.");
            using (var ids = new Pin(contexts)) using (var batches = new Pin(groups)) using (var pixels = new Pin(taps))
                return groupedSmear(ids.Pointer, contexts.Length, batches.Pointer, groupCount, pixels.Pointer, tapCount);
        }
        internal static bool SupportsSignedRelief { get; private set; } // By Claude (0.43.69)
        internal static bool SupportsLayerAdjustments { get; private set; } // By Claude (0.43.71)
        internal static bool SupportsBlendModes { get; private set; } // By Claude (0.43.95)
        // By Claude (0.43.69): an older helper cannot paint signed relief brushes; those strokes use the CPU.
        internal static bool PaintsShape(TextureBrushShape shape) { return shape == null || !shape.SignedRelief || SupportsSignedRelief; }
        private static BufferCall texelMask;
        internal static int SetTexelMask(int id,uint[] bits)
        {
            if(!SupportsGpuBlur)throw new NotSupportedException("The installed GPU helper cannot blur.");
            if(texelMask==null)texelMask=Bind<BufferCall>("CFMP_SetTexelMask");
            using(var pin=new Pin(bits))return texelMask(id,pin.Pointer,bits==null?0:bits.Length);
        }
        internal static int SetTransparencyBase(int id,byte[] rgba){using(var p=new Pin(rgba))return Api.TransparencyBase(id,p.Pointer,rgba==null?0:rgba.Length);}
        internal static int Begin(int id){return Api.Begin(id);}
        internal static int BeginSkinStroke(int id)
        {
            if (!SupportsSkinStrokeSeams) throw new NotSupportedException("The installed GPU helper needs updating for direct skin-layer edge padding.");
            return beginSkinStroke(id);
        }
        [StructLayout(LayoutKind.Sequential,Pack=4)]
        internal struct CloneFace { internal Vector2 A,B,C; internal int Document,Repeat; }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int CloneSourceCall(int id,IntPtr view,IntPtr faces,int count,IntPtr donors,int sources);
        private static CloneSourceCall cloneSource;
        internal static int SetCloneSource(int id,Vector4[] view,CloneFace[] faces,int[] donors)
        {
            if(cloneSource==null)cloneSource=Bind<CloneSourceCall>("CFMP_SetCloneSource");
            using(var v=new Pin(view))using(var f=new Pin(faces))using(var d=new Pin(donors))
                return cloneSource(id,v.Pointer,f.Pointer,faces==null?0:faces.Length,d.Pointer,donors.Length);
        }
        [StructLayout(LayoutKind.Sequential, Pack=4)]
        internal struct Drawing
        {
            internal Vector2 End, Bend;
            internal float Kind, Filled, PenRadius, UnitsPerPixel;
            internal float Spacing, Angle, ProjectionDepth, Aspect;
        }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int DrawingCall(int id, IntPtr triangles, int count, ref Parameters parameters, ref Drawing drawing);
        internal const uint BucketEraseFlag = 1u << 28;
        private static DrawingCall drawShape;
        private static PairCall rewindDrawing;
        internal static void RequireDrawing()
        {
            if (drawShape == null) drawShape = Bind<DrawingCall>("CFMP_DrawShapeV2");
            if (rewindDrawing == null) rewindDrawing = Bind<PairCall>("CFMP_RewindDrawing");
        }
        internal static int RewindDrawing(int id, int stroke) { return rewindDrawing(id, stroke); }
        internal static int DrawShape(int id, Triangle[] triangles, ref Parameters parameters, ref Drawing drawing)
        {
            if (parameters.TriangleCount==0 || parameters.TriangleCount>triangles.Length)
                throw new ArgumentOutOfRangeException("triangles");
            using (var p = new Pin(triangles)) return drawShape(id, p.Pointer, (int)parameters.TriangleCount, ref parameters, ref drawing);
        }
        internal static int Dab(int id,Triangle[] triangles,int count,ref Parameters parameters)
        {
            if((parameters.Flags&(DistanceRoundFlag|FlexibleImageFlag))!=0 && !SupportsCoverageWrap)
                throw new NotSupportedException("The installed GPU helper needs updating for improved surface wrapping. Install the matching helper or select CPU painting.");
            if((parameters.Flags&SurfaceDistanceFlag)!=0 && !SupportsSurfaceDistance)
                throw new NotSupportedException("The installed GPU helper needs updating for surface-distance wrapping. Install the matching helper or select CPU painting.");
            if((parameters.Flags&129u)==129u && !SupportsMultiMeshWrap)
                throw new NotSupportedException("The installed GPU helper cannot wrap across meshes. Install the matching helper or select CPU painting.");
            using(var p=new Pin(triangles))return Api.Dab(id,p.Pointer,count,ref parameters);
        }
        internal static int Commit(int id,int stroke){return Api.Commit(id,stroke);}
        internal static int Cancel(int id,int stroke){return Api.Cancel(id,stroke);}
        internal static int CancellationResult(int id,int sequence){return Api.CancellationResult(id,sequence);}
        internal static int Release(int id){return Api.Release(id);}
        internal static bool TryFinishRelease(int id, int sequence)
        {
            if (Api.AcknowledgeRelease != null) return Api.AcknowledgeRelease(id, sequence) == 1;
            // Older helpers keep completed records available through GetStatus.
            return Status(id).CompletedSequence >= sequence;
        }
        internal static IntPtr EventFunction(){return Api.Event();}
        internal static StatusInfo Status(int id){StatusInfo result;Api.Status(id,out result);return result;}
        internal static IntPtr Preview(int id){return Api.Preview(id);}
        internal static IntPtr TransparencyPreview(int id){return Api.Transparency(id);}
        internal static IntPtr InspectionPreview(int id){return Api.Inspection(id);}
        internal static int SetInspectionMode(int id,int mode){return Api.InspectionMode(id,mode);}
        internal static int CopyChangedTiles(int id,int[] keys,byte[] bytes){using(var k=new Pin(keys))using(var p=new Pin(bytes))return Api.Copy(id,k.Pointer,keys.Length,p.Pointer,bytes.Length);}
        internal static string Error(int id)
        {byte[] data=new byte[4096];using(var p=new Pin(data))Api.Error(id,p.Pointer,data.Length);int end=Array.IndexOf(data,(byte)0);return Encoding.UTF8.GetString(data,0,end<0?data.Length:end);}
        internal static int Check(int id,int result){if(result<=0)throw new InvalidOperationException(result==-2?"The GPU paint queue is full. Release the mouse and let this stroke finish.":Error(id));return result;}
    }
}
