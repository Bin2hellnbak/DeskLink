using System.Runtime.InteropServices;

namespace DeskLink;

sealed record ScreenMode(string Monitor,uint Source,uint Width,uint Height,int X,int Y,
    uint Rotation,uint Scaling,uint Numerator,uint Denominator,uint Scan,int? ScalePercent=null,bool? Hdr=null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ScalePending {get;init;}
    [System.Text.Json.Serialization.JsonIgnore]
    public string Description=>$"{Width} × {Height} · {Hertz:0.##} Hz · "+
        (ScalePercent is int scale ? $"{scale}%" : "Scale not saved")+
        (Hdr is bool hdr ? (hdr ? " · HDR on" : " · HDR off") : "");
    public double Hertz=>Denominator==0 ? 0 : (double)Numerator/Denominator;
}

sealed record Layout(ScreenMode[] Screens)
{
    public bool Valid=>Screens is {Length:>0 and <=64} &&
        Screens.All(s=>s!=null && !string.IsNullOrWhiteSpace(s.Monitor) &&
            s.Width is >0 and <=65535 && s.Height is >0 and <=65535 &&
            (s.ScalePercent==null || WindowsDisplays.ValidScale(s.ScalePercent.Value)) &&
            s.Rotation is >=1 and <=4 && s.Denominator>0 && s.Hertz is >0 and <=2000) &&
        Screens.Any(s=>s.X==0 && s.Y==0) &&
        Screens.Select(s=>s.Monitor).Distinct(StringComparer.OrdinalIgnoreCase).Count()==Screens.Length;

    public bool Matches(Layout other)=>Compare(other,true);
    // Preserve a clipped value for rollback, but require an actual in-range
    // DPI step before confirming a profile that specifies scale.
    public bool Verified(Layout actual)=>Matches(actual) &&
        !actual.Screens.Any(s=>s.ScalePending && Screens.Any(t=>t.ScalePercent!=null &&
            string.Equals(s.Monitor,t.Monitor,StringComparison.OrdinalIgnoreCase)));
    public bool SameGeometry(Layout other)=>Compare(other,false);
    bool Compare(Layout other,bool settings)=>Screens.Length==other.Screens.Length &&
        Screens.All(s=>other.Screens.Any(t=>string.Equals(s.Monitor,t.Monitor,StringComparison.OrdinalIgnoreCase) &&
            s.Width==t.Width && s.Height==t.Height && s.X==t.X && s.Y==t.Y &&
            s.Rotation==t.Rotation && s.Scaling==t.Scaling && s.Scan==t.Scan &&
            (ulong)s.Numerator*t.Denominator==(ulong)t.Numerator*s.Denominator &&
            (!settings || ((s.ScalePercent==null || s.ScalePercent==t.ScalePercent) &&
                (s.Hdr==null || s.Hdr==t.Hdr)))));
}

interface IDisplays
{
    Layout Read();
    Action Validate(Layout layout);
    void ApplySettings(Layout layout);
    bool Visible();
    void Recover();
}

// Legacy CCD mode indices (without QDC_VIRTUAL_MODE_AWARE). Rebuild paths
// from currently available monitors instead of replaying stale adapter LUIDs.
sealed class WindowsDisplays : IDisplays
{
    const uint All=1,Active=2,UseSupplied=0x20,Test=0x40,Apply=0x80;
    [StructLayout(LayoutKind.Sequential,Pack=4)]
    struct Route
    {
        public long SourceAdapter;
        public uint Source,SourceMode,SourceStatus;
        public long Adapter;
        public uint Target,TargetMode,Technology,Rotation,Scaling,Numerator,Denominator,Scan;
        public int Available;
        public uint Status,Flags;
    }
    [StructLayout(LayoutKind.Sequential,Size=64)]
    struct Mode
    {
        public uint Type,Id;
        public long Adapter;
        public uint Width,Height,PixelFormat;
        public int X,Y;
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode,Pack=4)]
    struct TargetName
    {
        public uint Type,Size;
        public long Adapter;
        public uint Id,Flags,Technology;
        public ushort Manufacturer,Product;
        public uint Connector;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)] public string? Friendly;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string? Path;
    }
    [DllImport("user32")] static extern int GetDisplayConfigBufferSizes(uint flags,out uint paths,out uint modes);
    [DllImport("user32")] static extern int QueryDisplayConfig(uint flags,ref uint count,[Out] Route[] paths,
        ref uint modeCount,[Out] Mode[] modes,nint topology);
    [DllImport("user32")] static extern int DisplayConfigGetDeviceInfo(ref TargetName name);
    [DllImport("user32")] static extern int SetDisplayConfig(uint count,[In] Route[]? paths,uint modeCount,[In] Mode[]? modes,uint flags);
    [DllImport("user32")] static extern int GetSystemMetrics(int metric);

    // DisplayConfig's source-DPI packets use steps relative to the current
    // recommended scale. Never persist that offset across resolution changes.
    static readonly int[] Steps=[100,125,150,175,200,225,250,300,350,400,450,500];
    internal static bool ValidScale(int scale)=>Array.IndexOf(Steps,scale)>=0;
    internal static int? Percent(int min,int current,int max)=>
        min<=0 && min>-Steps.Length && max>=0 && current>=min && current<=max &&
        (long)current-min<Steps.Length ? Steps[current-min] : null;
    internal static int? EffectivePercent(int min,int current,int max)
    {
        // Windows clips ordinary out-of-range offsets after a manual mode
        // switch. Reject sentinel values such as custom system-wide scaling.
        if(current<=-Steps.Length || current>=Steps.Length || min>max) return null;
        return Percent(min,Math.Clamp(current,min,max),max);
    }

    internal static int Offset(int min,int max,int percent)
    {
        int index=Array.IndexOf(Steps,percent);
        if(index<0 || Percent(min,min+index,max)!=percent) throw new IOException("Scale unavailable.");
        return min+index;
    }

    [StructLayout(LayoutKind.Sequential,Pack=4)]
    struct Setting
    {
        public int Type,Size;
        public long Adapter;
        public uint Id;
        public int Value;
    }
    [StructLayout(LayoutKind.Sequential,Pack=4)]
    struct DpiInfo
    {
        public Setting Header; // Value is the minimum step
        public int Current,Max;
    }
    [StructLayout(LayoutKind.Sequential,Pack=4)]
    struct ColorInfo
    {
        public Setting Header; // Value contains capability and user flags
        public uint Encoding,Bits,ActiveMode;
    }
    [DllImport("user32")] static extern int DisplayConfigGetDeviceInfo(ref DpiInfo info);
    [DllImport("user32")] static extern int DisplayConfigGetDeviceInfo(ref ColorInfo info);
    [DllImport("user32")] static extern int DisplayConfigSetDeviceInfo(ref Setting request);

    static DpiInfo Dpi(Route r)
    {
        var info=new DpiInfo { Header=new() { Type=-3,Size=Marshal.SizeOf<DpiInfo>(),
            Adapter=r.SourceAdapter,Id=r.Source } };
        if(DisplayConfigGetDeviceInfo(ref info)!=0) throw new IOException("Cannot read Windows display scale.");
        return info;
    }

    // Windows 11 24H2 distinguishes HDR from automatic colour management.
    // Never use the older advanced-colour switch as a proxy for HDR.
    static bool? Hdr(Route r)
    {
        var info=new ColorInfo { Header=new() { Type=15,Size=Marshal.SizeOf<ColorInfo>(),
            Adapter=r.Adapter,Id=r.Target } };
        if(DisplayConfigGetDeviceInfo(ref info)!=0 || (info.Header.Value&16)==0) return null;
        return info.ActiveMode==2;
    }

    static void Set(int type,long adapter,uint id,int value)
    {
        var request=new Setting {Type=type,Size=Marshal.SizeOf<Setting>(),Adapter=adapter,Id=id,Value=value};
        int code=DisplayConfigSetDeviceInfo(ref request);
        if(code!=0) throw new IOException($"Display setting rejected ({code}).");
    }

    static (Route[],Mode[]) Query(uint flags)
    {
        for(int attempt=0;attempt<4;attempt++)
        {
            if(GetDisplayConfigBufferSizes(flags,out var n,out var m)!=0 || n>16384 || m>16384) break;
            var routes=new Route[n];
            var modes=new Mode[m];
            int result=QueryDisplayConfig(flags,ref n,routes,ref m,modes,0);
            if(result==122) continue; // A hotplug changed the buffer size.
            if(result!=0) break;
            return (routes[..(int)n],modes[..(int)m]);
        }
        throw new IOException("Windows display information is unavailable.");
    }

    static string? Identity(Route r)
    {
        var info=new TargetName {Type=2,Size=(uint)Marshal.SizeOf<TargetName>(),Adapter=r.Adapter,Id=r.Target};
        return DisplayConfigGetDeviceInfo(ref info)==0 ? info.Path : null;
    }

    public Layout Read()
    {
        var (routes,modes)=Query(Active);
        var screens=new List<ScreenMode>();
        foreach(var r in routes)
        {
            if(r.Available==0 || (r.Flags&1)==0 || r.SourceMode>=modes.Length ||
                modes[r.SourceMode].Type!=1 || Identity(r) is not {Length:>0} id) throw new IOException();
            var m=modes[r.SourceMode];
            var dpi=Dpi(r);
            screens.Add(new(id,r.Source,m.Width,m.Height,m.X,m.Y,r.Rotation,r.Scaling,r.Numerator,r.Denominator,r.Scan,
                EffectivePercent(dpi.Header.Value,dpi.Current,dpi.Max),Hdr(r)) {
                ScalePending=dpi.Current<dpi.Header.Value || dpi.Current>dpi.Max
            });
        }
        var layout=new Layout(screens.ToArray());
        if(!layout.Valid) throw new IOException("No usable display layout.");
        return layout;
    }

    public void ApplySettings(Layout layout)
    {
        // Resolve live source/target IDs after every mode change, including HDR.
        var (paths,_)=Query(Active);
        var active=paths.ToDictionary(r=>Identity(r)??throw new IOException(),StringComparer.OrdinalIgnoreCase);
        foreach(var s in layout.Screens) {
            var r=active[s.Monitor];
            if(s.Hdr is bool hdr && Hdr(r) is bool current && current!=hdr) {
                Set(16,r.Adapter,r.Target,hdr ? 1 : 0);
                return; // HDR can rebuild the paths.
            }
        }
        foreach(var s in layout.Screens) {
            if(s.ScalePercent is not int scale) continue;
            var r=active[s.Monitor];
            var dpi=Dpi(r);
            // A resolution change can leave the previous relative step outside
            // the new range. Rebase the requested percentage even in that case.
            int? now=Percent(dpi.Header.Value,dpi.Current,dpi.Max);
            if(now!=scale) Set(-4,r.SourceAdapter,r.Source,Offset(dpi.Header.Value,dpi.Max,scale));
        }
    }

    public Action Validate(Layout layout)
    {
        if(!layout.Valid) throw new IOException("Invalid layout.");
        var (paths,_)=Query(All);
        var outputs=paths.Where(p=>p.Available!=0).GroupBy(p=>(p.Adapter,p.Target))
            .Select(g=>(Id:Identity(g.First()),Routes:g.ToArray())).ToArray();
        var routes=new List<Route>();
        var modes=new List<Mode>();
        foreach(var s in layout.Screens)
        {
            var output=outputs.Single(x=>string.Equals(x.Id,s.Monitor,StringComparison.OrdinalIgnoreCase));
            var r=output.Routes.First(p=>p.Source==s.Source);
            int index=modes.FindIndex(m=>m.Adapter==r.SourceAdapter && m.Id==r.Source);
            if(index<0)
            {
                index=modes.Count;
                modes.Add(new Mode{Type=1,Adapter=r.SourceAdapter,Id=r.Source,Width=s.Width,Height=s.Height,
                    PixelFormat=4,X=s.X,Y=s.Y});
            }
            else if(modes[index].Width!=s.Width || modes[index].Height!=s.Height ||
                    modes[index].X!=s.X || modes[index].Y!=s.Y) throw new IOException();
            r.SourceMode=(uint)index;
            r.TargetMode=uint.MaxValue; // Let Windows derive compatible signal timings.
            r.Flags=1;
            r.SourceStatus=r.Status=0;
            r.Rotation=s.Rotation;
            r.Scaling=s.Scaling;
            r.Numerator=s.Numerator;
            r.Denominator=s.Denominator;
            r.Scan=s.Scan;
            routes.Add(r);
        }
        var plan=routes.ToArray();
        var sourceModes=modes.ToArray();
        void Submit(uint operation)
        {
            int error=SetDisplayConfig((uint)plan.Length,plan,(uint)sourceModes.Length,sourceModes,UseSupplied|operation);
            if(error!=0) throw new IOException($"Windows rejected the display configuration ({error}).");
        }
        Submit(Test);
        return ()=>Submit(Apply);
    }

    public bool Visible()
    {
        try {return GetSystemMetrics(80)>0 && Query(Active).Item1.Any(r=>(r.Flags&1)!=0 && r.Available!=0);}
        catch {return false;}
    }

    public void Recover()
    {
        // Ask Windows for its last saved topology, then try available devices.
        foreach(uint topology in new uint[]{15,4,1,8})
        {
            if(SetDisplayConfig(0,null,0,null,Apply|topology)==0 && Visible()) return;
        }
    }
}
