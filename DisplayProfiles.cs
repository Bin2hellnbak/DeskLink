using System.Diagnostics;
using System.Text.Json;

namespace DeskLink;

sealed record DisplayProfile(string Name,Layout Layout);
sealed record ProfileState(string[] Options,string? Current,bool Online);

sealed class DisplayProfiles
{
    readonly string file;
    readonly IDisplays displays;
    readonly Action signal;
    readonly Func<DisplayGuard?> startGuard;
    readonly object gate=new();
    DisplayProfile[] profiles=[];
    volatile ProfileState snapshot=new([],null,false);
    long lastRead;
    int dirty=1;
    bool damaged;
    public ProfileState State=>snapshot;
    public bool Damaged=>damaged;
    public string Describe(string? name)
    {
        var layout=profiles.FirstOrDefault(p=>p.Name==name)?.Layout;
        return layout==null ? "" : string.Join(Environment.NewLine,layout.Screens.Select(s=>
            (layout.Screens.Length>1 ? (s.X==0 && s.Y==0 ? "Primary · " : $"({s.X}, {s.Y}) · ") : "")+s.Description));
    }

    public DisplayProfiles(string folder,Action signal,IDisplays? displays=null,Func<DisplayGuard?>? startGuard=null)
    {
        this.signal=signal;
        this.displays=displays??new WindowsDisplays();
        this.startGuard=startGuard??DisplayGuard.Start;
        file=Path.Combine(folder,"display-profiles.json");
        if(!File.Exists(file)) return;
        try {
            if(new FileInfo(file).Length>4_000_000) throw new IOException();
            var saved=JsonSerializer.Deserialize<DisplayProfile[]>(File.ReadAllBytes(file))!;
            if(saved.Length>64 || saved.Any(p=>Name(p.Name)!=p.Name || !p.Layout.Valid) ||
                saved.Select(p=>p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=saved.Length)
                throw new IOException();
            profiles=saved;
            snapshot=new(Names(),null,false);
        }
        catch {damaged=true;}
    }

    static string Name(string input)
    {
        string name=input.Trim().Normalize();
        if(name.Length is <1 or >64 || name.Any(char.IsControl) || name.Contains('"') || name.EndsWith('\\') ||
           name.ToLowerInvariant() is "unknown" or "unavailable")
            throw new ArgumentException("Use 1–64 characters without quotes or a trailing backslash. Unknown and unavailable are reserved.");
        return name;
    }
    string[] Names()=>profiles.Select(p=>p.Name).ToArray();

    public void Changed()
    {
        if(snapshot.Options.Length==0) return;
        Interlocked.Exchange(ref dirty,1);
        signal();
    }

    // Keep rapid media updates independent of slow display driver calls.
    public ProfileState Refresh()
    {
        if(!Monitor.TryEnter(gate)) return snapshot;
        try {
            if(profiles.Length==0 || (Volatile.Read(ref dirty)==0 && Environment.TickCount64-lastRead<15000))
                return snapshot;
            Interlocked.Exchange(ref dirty,0);
            try {
                var actual=displays.Read();
                snapshot=new(Names(),profiles.OrderByDescending(p=>p.Layout.Screens.Count(s=>s.ScalePercent!=null)).FirstOrDefault(p=>p.Layout.Verified(actual))?.Name,true);
                lastRead=Environment.TickCount64;
            }
            catch {snapshot=new(Names(),null,false);lastRead=Environment.TickCount64-13000;}
            return snapshot;
        }
        finally {Monitor.Exit(gate);}
    }

    public void Edit(string? original,string? requested,bool replace=false)
    {
        lock(gate)
        {
            if(damaged) throw new IOException("Cannot update an unreadable profile file.");
            var next=profiles.ToList();
            int index=next.FindIndex(p=>p.Name==original);
            if(original!=null && index<0) throw new ArgumentException("That profile no longer exists.");
            if(requested==null && index>=0) next.RemoveAt(index);
            else
            {
                string name=Name(requested??"");
                if(next.Any(p=>p.Name!=original && string.Equals(p.Name,name,StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException("A profile already has that name.");
                if(index>=0 && !replace) next[index]=next[index] with {Name=name};
                else
                {
                    if(index<0 && next.Count>=64) throw new ArgumentException("You can save up to 64 profiles.");
                    var current=displays.Read();
                    if(!current.Valid || !displays.Visible()) throw new IOException();
                    if(current.Screens.Any(s=>s.ScalePercent==null)) throw new ArgumentException("Choose a standard Windows display scale before saving.");
                    displays.Validate(current);
                    if(!current.Verified(displays.Read())) throw new ArgumentException("Wait for Windows to finish applying the layout and confirm each display scale.");
                    var match=next.FirstOrDefault(p=>p.Name!=original && p.Layout.Matches(current) && current.Matches(p.Layout));
                    if(match!=null) throw new ArgumentException($"This layout is already saved as {match.Name}.");
                    if(index>=0) next[index]=new(name,current);
                    else next.Add(new(name,current));
                }
            }
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            string temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    JsonSerializer.Serialize(stream,next);
                    stream.Flush(true);
                }
                File.Move(temp,file,true);
            }
            finally {if(File.Exists(temp)) File.Delete(temp);}
            profiles=next.ToArray();
            snapshot=new(Names(),null,false);
            dirty=1;
            Refresh();
            signal();
        }
    }

    public bool Switch(string name,Func<bool> authorized)
    {
        if(!Monitor.TryEnter(gate,250)) return false;
        try
        {
            var target=profiles.FirstOrDefault(p=>string.Equals(p.Name,name,StringComparison.OrdinalIgnoreCase))?.Layout;
            if(target==null || !target.Valid || !authorized()) return false;
            var previous=displays.Read();
            if(!previous.Valid || !displays.Visible()) return false;
            if(target.Verified(previous)) {
                Thread.Sleep(350);
                return authorized() && displays.Visible() && target.Verified(displays.Read());
            }
            if(previous.Screens.Any(s=>s.ScalePercent==null)) return false;
            displays.Validate(previous);
            using var guard=startGuard();
            if(!previous.Matches(displays.Read())) return false;
            var apply=displays.Validate(target);
            if(!previous.Matches(displays.Read()) || !authorized() || guard?.Expired==true) return false;
            guard?.Arm();
            try
            {
                if(!target.SameGeometry(previous)) apply();
                if(Settle(displays,target,8000,()=>authorized() && guard?.Expired!=true)) {
                    guard?.Disarm();
                    return true;
                }
            }
            catch { }
            Restore(displays,previous);
            if(displays.Visible()) guard?.Disarm();
            return false;
        }
        catch {return false;}
        finally {
            Interlocked.Exchange(ref dirty,1);
            Monitor.Exit(gate);
            signal();
        }
    }

    // Re-query after topology and HDR transitions. Windows can report an
    // intermediate layout, then change its DPI or refresh rate again.
    static bool Settle(IDisplays displays,Layout target,int budget,Func<bool> allowed)
    {
        long start=Environment.TickCount64, stable=-1, nextSetting=0;
        bool checkedSettings=false;
        while(Environment.TickCount64-start<budget && allowed()) {
            try {
                var actual=displays.Read();
                var now=Environment.TickCount64;
                if(!checkedSettings && target.SameGeometry(actual) && allowed()) {
                    checkedSettings=true;
                    nextSetting=now+600;
                    displays.ApplySettings(target);
                }
                else if(displays.Visible() && target.Verified(actual)) {
                    if(stable<0) stable=now;
                    if(now-stable>=650) return allowed();
                } else {
                    stable=-1;
                    if(target.SameGeometry(actual) && now>=nextSetting && allowed()) {
                        nextSetting=now+600;
                        displays.ApplySettings(target);
                    }
                }
            } catch {stable=-1;}
            Thread.Sleep(150);
        }
        return false;
    }

    internal static void Restore(IDisplays displays,Layout previous)
    {
        try {
            bool restoreGeometry=true;
            try {restoreGeometry=!previous.SameGeometry(displays.Read()) || !displays.Visible();} catch {}
            if(restoreGeometry) displays.Validate(previous)();
            if(Settle(displays,previous,3200,()=>true)) return;
            // A missing optional setting must not replace a visible, restored desktop.
            if(displays.Visible() && previous.SameGeometry(displays.Read())) return;
        } catch {}
        try {displays.Recover();} catch {}
    }
}

// Started only for a real switch. The helper captures its own safe layout.
// It survives failure of the tray process and accepts no paths or mode data.
sealed class DisplayGuard : IDisposable
{
    readonly string id=@"Local\DeskLink.Display."+Guid.NewGuid().ToString("N");
    readonly EventWaitHandle ready,done;
    readonly Process child;
    readonly Stopwatch time=Stopwatch.StartNew();
    bool armed;
    public void Arm()=>armed=true;
    public void Disarm()=>armed=false;
    public bool Expired=>time.ElapsedMilliseconds>12000 || child.HasExited;
    public static DisplayGuard Start()=>new();
    DisplayGuard()
    {
        ready=new(false,EventResetMode.ManualReset,id+".ready");
        done=new(false,EventResetMode.ManualReset,id+".done");
        try {
            child=Process.Start(new ProcessStartInfo(Environment.ProcessPath!,"--display-guard "+id)
                {UseShellExecute=false,CreateNoWindow=true}) ?? throw new IOException();
            if(!ready.WaitOne(4000) || child.HasExited) throw new IOException();
        }
        catch {done.Set();done.Dispose();ready.Dispose();child?.Dispose();throw;}
    }

    public static bool Handle(string[] args)
    {
        if(args.Length!=3 || args[1]!="--display-guard") return false;
        try {
            const string prefix=@"Local\DeskLink.Display.";
            string id=args[2];
            if(!id.StartsWith(prefix,StringComparison.Ordinal) || !Guid.TryParseExact(id[prefix.Length..],"N",out _))
                return true;
            using var ready=EventWaitHandle.OpenExisting(id+".ready");
            using var done=EventWaitHandle.OpenExisting(id+".done");
            var displays=new WindowsDisplays();
            var before=displays.Read();
            if(!before.Valid || !displays.Visible()) return true;
            ready.Set();
            if(!done.WaitOne(15000))
            {
                for(int attempt=0;attempt<3;attempt++)
                {
                    DisplayProfiles.Restore(displays,before);
                    if(displays.Visible()) break;
                    Thread.Sleep(1000);
                }
            }
        }
        catch {}
        return true;
    }

    public void Dispose()
    {
        if(!armed) done.Set();
        done.Dispose();
        ready.Dispose();
        child.Dispose();
    }
}
