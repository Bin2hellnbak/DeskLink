using System.Runtime.InteropServices;

namespace DeskLink;

sealed record ScreenMode(string Monitor,uint Source,uint Width,uint Height,int X,int Y,
    uint Rotation,uint Scaling,uint Numerator,uint Denominator,uint Scan)
{
    public double Hertz=>Denominator==0 ? 0 : (double)Numerator/Denominator;
}

sealed record Layout(ScreenMode[] Screens)
{
    public bool Valid=>Screens is {Length:>0 and <=64} &&
        Screens.All(s=>s!=null && !string.IsNullOrWhiteSpace(s.Monitor) &&
            s.Width is >0 and <=65535 && s.Height is >0 and <=65535 &&
            s.Rotation is >=1 and <=4 && s.Denominator>0 && s.Hertz is >0 and <=2000) &&
        Screens.Any(s=>s.X==0 && s.Y==0) &&
        Screens.Select(s=>s.Monitor).Distinct(StringComparer.OrdinalIgnoreCase).Count()==Screens.Length;

    public bool Matches(Layout other)=>Screens.Length==other.Screens.Length &&
        Screens.All(s=>other.Screens.Any(t=>string.Equals(s.Monitor,t.Monitor,StringComparison.OrdinalIgnoreCase) &&
            s.Width==t.Width && s.Height==t.Height && s.X==t.X && s.Y==t.Y &&
            s.Rotation==t.Rotation && s.Scaling==t.Scaling && s.Scan==t.Scan &&
            Math.Abs(s.Hertz-t.Hertz)<0.01));
}

interface IDisplays
{
    Layout Read();
    Action Validate(Layout layout);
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
            screens.Add(new(id,r.Source,m.Width,m.Height,m.X,m.Y,r.Rotation,r.Scaling,r.Numerator,r.Denominator,r.Scan));
        }
        var layout=new Layout(screens.ToArray());
        if(!layout.Valid) throw new IOException("No usable display layout.");
        return layout;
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
