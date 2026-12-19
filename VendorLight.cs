using System.Text.Json;

namespace DeskLink;

sealed record RgbState(bool Enabled=false,int Level=100,int R=255,int G=255,int B=255,bool Controlled=false,string Effect="solid")
{
    internal bool Animated=>Enabled && Level>0 && Effect is "cycle" or "wave";
    public int Color {
        get {
            int Scale(int channel)=>Enabled ? (channel*Level+50)/100 : 0;
            return Scale(R) | Scale(G)<<8 | Scale(B)<<16;
        }
    }

    public RgbState Apply(string payload)
    {
        var values=Lighting.Parse(payload);
        using var doc=JsonDocument.Parse(payload);
        string effect=doc.RootElement.TryGetProperty("effect",out var item)
            ? item.GetString() ?? throw new JsonException() : values.ContainsKey("Color") ? "solid" : Effect;
        if(effect is not ("solid" or "cycle" or "wave")) throw new JsonException();
        var color=values.GetValueOrDefault("Color",R | G<<8 | B<<16);
        return new(values.GetValueOrDefault("AmbientLightingEnabled",Enabled?1:0)!=0,
            values.GetValueOrDefault("Brightness",Level),color&255,color>>8&255,color>>16&255,true,effect);
    }
}

sealed class VendorLight(string flag,IRgbDriver driver,Action signal,Task? startup=null)
{
    readonly SemaphoreSlim gate=new(1);
    volatile bool enabled=File.Exists(flag);
    volatile RgbState state=new();
    volatile string? error;
    CancellationTokenSource? monitor;
    int? appliedRevision;
    long retryAt;
    long restoreDeadline;

    // The enabled marker doubles as the per-user RGB preference. A plain
    // "1" from older versions means enabled but under vendor control.
    static readonly JsonSerializerOptions SavedFields=new(){IgnoreReadOnlyProperties=true};
    async Task SaveOverride(RgbState? target)
    {
        string temp=flag+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            File.WriteAllText(temp,target==null ? "1" : JsonSerializer.Serialize(target,SavedFields));
            // A just-created opt-in file can still be open briefly in Windows.
            for(int attempt=0;;attempt++) {
                try {File.Move(temp,flag,true);break;}
                catch(Exception ex) when(attempt<3 && (ex is IOException or UnauthorizedAccessException) && File.Exists(flag)) {
                    await Task.Delay(25<<attempt);
                }
            }
        }
        finally {if(File.Exists(temp)) File.Delete(temp);}
    }

    public async Task Resume()
    {
        if(!enabled) return;
        await gate.WaitAsync();
        try {
            if(!enabled || monitor!=null || new FileInfo(flag).Length is <=1 or >1024) return;
            var saved=JsonSerializer.Deserialize<RgbState>(File.ReadAllBytes(flag));
            if(saved is not {Controlled:true,Effect:"solid" or "cycle" or "wave",Level:>=0 and <=100,R:>=0 and <=255,G:>=0 and <=255,B:>=0 and <=255})
                return;
            // Never block the API or the driver gate waiting for Home Assistant.
            // A new command supersedes the saved colour immediately.
            Track(saved,null);
            restoreDeadline=Environment.TickCount64+20000;
            Waiting();
        }
        catch(Exception ex) when(ex is JsonException or IOException or UnauthorizedAccessException)
        {
            error="Could not read saved colour · Set PC RGB to retry";
        }
        finally {gate.Release();}
    }

    void Track(RgbState target,int? revision)
    {
        if(state.Animated!=target.Animated) Animate(target.Animated);
        state=target;
        restoreDeadline=0;
        appliedRevision=revision;
        retryAt=0;
        error=null;
        if(monitor==null) {
            monitor=new();
            _=MonitorSession(monitor.Token);
        }
    }

    void Waiting()
    {
        string message=driver switch {
            IReconnectableRgb=>"Waiting for iCUE · Check SDK access and Memory Mode",
            AuraDriver=>"Waiting for ASUS · Select Static, Single in Aura Sync",
            _=>"Waiting for Razer · Check Chroma Apps"
        };
        appliedRevision=null;
        if(error==message) return;
        error=message;
        signal();
    }

    // One timer across vendors, no timer when idle. Slow drivers skip frames.
    static readonly object ClockLock=new();
    static readonly HashSet<VendorLight> Active=[];
    static VendorLight[] running=[];
    static readonly System.Threading.Timer Clock=new(t=>{
        long now=Environment.TickCount64;
        foreach(var lamp in Volatile.Read(ref running)) _=lamp.Frame(now);
    },null,Timeout.Infinite,Timeout.Infinite);

    void Animate(bool active)
    {
        lock(ClockLock) {
            if(active) {
                if(Active.Add(this) && Active.Count==1) Clock.Change(50,50);
            } else if(Active.Remove(this) && Active.Count==0) Clock.Change(Timeout.Infinite,Timeout.Infinite);
            Volatile.Write(ref running,Active.ToArray());
        }
    }

    static int Phase(RgbState target,long now)
    {
        int period=target.Effect=="wave" ? 6000 : 18000;
        return (int)(now%period)*Rainbow.Turn/period;
    }

    Task Paint(RgbState target,long now)=>target.Animated
        ? driver.Frame(Phase(target,now),target.Level,target.Effect=="wave")
        : driver.Set(target.Color);

    async Task Frame(long now)
    {
        if(!gate.Wait(0)) return;
        try {
            if(Environment.TickCount64-now>=50 || !state.Animated || monitor==null || appliedRevision==null ||
                driver is IReconnectableRgb sdk && (!sdk.Online || sdk.Revision!=appliedRevision) ||
                driver is AuraDriver aura && !aura.Streaming) return;
            await Paint(state,now);
        }
        catch {
            if(driver is not IReconnectableRgb) try {await driver.Release();} catch {}
            Waiting();
        }
        finally {gate.Release();}
    }

    async Task RefreshDriver()
    {
        if(startup is {IsCompleted:false} && Environment.TickCount64<restoreDeadline) return;
        if(driver is not IReconnectableRgb sdk) {
            if(Environment.TickCount64<retryAt) return;
            try {
                if(appliedRevision==null) {
                    await Paint(state,Environment.TickCount64);
                    appliedRevision=0;
                    error=null;
                    signal();
                } else await driver.Check();
            }
            catch {
                try {await driver.Release();} catch {}
                Waiting();
                if(driver is AuraDriver) retryAt=Environment.TickCount64+30000;
            }
            return;
        }
        // The iCUE SDK reconnects itself. A new session can be fully online
        // between two ticks, and its device list can still be populating.
        // On cold startup we must start the SDK before it can signal Online.
        if(sdk.Listening && !sdk.Online) {Waiting();retryAt=0;return;}
        int revision=sdk.Revision;
        if(appliedRevision==revision || Environment.TickCount64<retryAt) return;
        try {await Paint(state,Environment.TickCount64);}
        catch {
            Waiting();
            retryAt=Environment.TickCount64+4000;
            return;
        }
        appliedRevision=revision;
        error=null;
        signal();
    }
#if TESTING
    internal async Task Tick()
    {
        await gate.WaitAsync();
        try {if(monitor!=null) await RefreshDriver();}
        finally {gate.Release();}
    }
#endif
    public bool Enabled=>enabled;
    public RgbState? State=>enabled ? state : null;
    public string Status=>!enabled ? "Off · Leave lighting to other apps" :
        error ?? (driver is AuraDriver aura && state.Controlled ? aura.Status+" · " : "") + (!state.Controlled ? "Ready · Waiting for Home Assistant" :
        state.Animated && driver is Chroma {DirectWave:true} ? $"O11D · Rainbow wave · {state.Level}%" :
        state.Animated ? $"Rainbow {state.Effect} · {state.Level}%" :
        state.Enabled ? $"Solid · #{state.R:X2}{state.G:X2}{state.B:X2} · {state.Level}%" : "LEDs off · Controlled by DeskLink");

    public async Task Enable(bool value)
    {
        await gate.WaitAsync();
        try
        {
            if(value) {
                Directory.CreateDirectory(Path.GetDirectoryName(flag)!);
                File.WriteAllText(flag,"1");
            } else File.Delete(flag);
            enabled=value;
            if(!value) await Release();
            signal();
        }
        finally {gate.Release();}
    }

    async Task Release()
    {
        if(state.Animated) Animate(false);
        monitor?.Cancel();
        monitor?.Dispose();
        monitor=null;
        try {await driver.Release();} catch { }
        state=state with {Enabled=false,Controlled=false,Effect="solid"};
        error=null;
    }

    async Task MonitorSession(CancellationToken stop)
    {
        try {
            using var timer=new PeriodicTimer(TimeSpan.FromSeconds(driver is IReconnectableRgb ? 1 : 5));
            while(await timer.WaitForNextTickAsync(stop))
            {
                await gate.WaitAsync(stop);
                try {
                    if(stop.IsCancellationRequested) return;
                    await RefreshDriver();
                }
                catch {Waiting();}
                finally {gate.Release();}
            }
        }
        catch(OperationCanceledException) {}
    }

    public async Task<int> Command(string payload,Func<bool> authorized)
    {
        if(!await gate.WaitAsync(1000)) return 503;
        try
        {
            if(!authorized()) return 403;
            if(!enabled) return 404;
            using var doc=JsonDocument.Parse(payload,new(){MaxDepth=4});
            if(doc.RootElement.TryGetProperty("release",out var release) && release.GetBoolean())
            {
                await SaveOverride(null);
                await Release();
            }
            else
            {
                var target=state.Apply(payload);
                if(driver is AuraDriver && target==state && appliedRevision!=null) return 204;
                if(target!=state) await SaveOverride(target);
                var sdk=driver as IReconnectableRgb;
                int revision=sdk?.Revision ?? 0;
                try {
                    await Paint(target,Environment.TickCount64);
                    Track(target,revision);
                }
                catch {
                    if(sdk==null) try {await driver.Release();} catch {}
                    // Keep the newest command, including OFF, through an outage.
                    Track(target,null);
                    Waiting();
                    return 409;
                }
            }
            signal();
            return 204;
        }
        finally {gate.Release();}
    }

    public async Task Close()
    {
        await gate.WaitAsync();
        try {await Release();}
        finally {gate.Release();}
    }
}

