using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Makaretu.Dns;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace DeskLink;

// Legacy installations already allowed shutdown and output switching via Media.
sealed record Sharing(bool Shutdown=false,bool Restart=false,bool Sleep=false,bool Cpu=true,
    bool Memory=true,bool Uptime=true,bool Display=true,bool Output=false,bool Rgb=true,bool Lock=false,string[]? Sensors=null)
{
    public bool HasSensor(string key)=>Sensors?.Contains(key)==true;
    public Sharing WithSensor(string key,bool on)
    {
        if(!PcSensors.List.Any(x=>x.Key==key)) throw new ArgumentException();
        var selected=(Sensors??[]).ToHashSet();
        if(on) selected.Add(key); else selected.Remove(key);
        return this with {Sensors=selected.Order().ToArray()};
    }

    public bool Allows(PowerAction action)=>action switch {
        PowerAction.Shutdown=>Shutdown,PowerAction.Restart=>Restart,PowerAction.Sleep=>Sleep,_=>false
    };

    public static Sharing Load(string folder,bool legacy)
    {
        string path=Path.Combine(folder,"sharing.json");
        try {
            if(File.Exists(path)) return JsonSerializer.Deserialize<Sharing>(File.ReadAllText(path)) ?? throw new JsonException();
            var initial=new Sharing(Shutdown:legacy,Output:legacy);
            initial.Save(folder);
            return initial;
        } catch {return new Sharing(Cpu:false,Memory:false,Uptime:false,Display:false,Rgb:false);}
    }

    public void Save(string folder)
    {
        Directory.CreateDirectory(folder);
        string file=Path.Combine(folder,"sharing.json");
        File.WriteAllText(file+".tmp",JsonSerializer.Serialize(this));
        File.Move(file+".tmp",file,true);
    }
}

static class WindowsSession
{
    public static readonly int Id=System.Diagnostics.Process.GetCurrentProcess().SessionId;
    [DllImport("wtsapi32.dll",ExactSpelling=true)]
    static extern bool WTSQuerySessionInformationW(nint server,int session,int type,out nint data,out int size);
    [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(nint data);

    // WTSInfoEx level 1. The union following Level has 8-byte alignment.
    [StructLayout(LayoutKind.Explicit,Size=20)]
    struct SessionHeader
    {
        [FieldOffset(0)] public int Level;
        [FieldOffset(8)] public int SessionId;
        [FieldOffset(12)] public int Connection;
        [FieldOffset(16)] public int Flags;
    }

    public static bool? Locked()
    {
        if(!WTSQuerySessionInformationW(0,Id,25,out var data,out var size)) return null;
        try {
            if(size<Marshal.SizeOf<SessionHeader>()) return null;
            var info=Marshal.PtrToStructure<SessionHeader>(data);
            if(info.Level!=1 || info.SessionId!=Id) return null;
            return info.Flags switch {0=>true,1=>false,_=>null};
        } finally {WTSFreeMemory(data);}
    }
}

// Serialize overlapping session and power notifications. Recheck the desired
// state after slow device work so an intervening lock wins over a resume.
sealed class SessionLighting(Func<bool?> readLock,params VendorLight[] lamps)
{
    readonly object gate=new();
    bool locked,asleep,locking;
    Task pending=Task.CompletedTask;
    public Task Current {get {lock(gate) return pending;}}

    public Task Change(bool? session=null,bool? sleep=null,bool? request=null)
    {
        lock(gate) {
            bool wasDark=locked || asleep || locking;
            bool resume=asleep && sleep==false;
            bool suspend=!asleep && sleep==true;
            locked=session??locked;
            asleep=sleep??asleep;
            locking=request??locking;
            bool dark=locked || asleep || locking;
            if(!resume && !suspend && wasDark==dark) return pending;
            var previous=pending;
            return pending=Task.Run(async ()=>{
                try {await previous;} catch {}
                if(resume) {
                    await Task.Delay(650);
                    lock(gate) {
                        if(asleep) return;
                        // The automatic resume can precede the lock notification.
                        if(readLock()==true) locked=true;
                    }
                    try {
                        await Task.WhenAll(lamps.Select(lamp=>lamp.PrepareWake())).WaitAsync(TimeSpan.FromSeconds(4));
                    } catch { /* Recover slow devices independently. */ }
                }
                bool sleeping,black;
                lock(gate) {
                    sleeping=asleep;
                    black=sleeping || locked || locking;
                }
                await Task.WhenAll(lamps.Select(lamp=>black ? lamp.Suspend(!sleeping) : lamp.Wake()));
            });
        }
    }
}

sealed class Bridge
{
#if TESTING
    const int Port=48527;
#else
    const int Port=48526;
#endif
    #if TESTING
    static readonly string Folder=Path.Combine(Path.GetTempPath(),"DeskLinkCheck"+Guid.NewGuid().ToString("N"));
#else
    static readonly string Folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DeskLink");
#endif
    static byte[] Secret(string file, Func<byte[]> generate, bool replace=false)
    {
        Directory.CreateDirectory(Folder);
        var path=Path.Combine(Folder,file);
        if (!replace && File.Exists(path))
            return ProtectedData.Unprotect(File.ReadAllBytes(path),null,DataProtectionScope.CurrentUser);
        var data=generate();
        File.WriteAllBytes(path+".tmp",ProtectedData.Protect(data,null,DataProtectionScope.CurrentUser));
        File.Move(path+".tmp",path,true);
        return data;
    }
    static byte[] Generate()
    {
        using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req=new CertificateRequest("CN=DeskLink",key,HashAlgorithmName.SHA256);
        using var cert=req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddYears(15));
        return cert.Export(X509ContentType.Pfx);
    }
    static string Token(bool rotate=false)=>Convert.ToHexString(Secret("access.bin",()=>RandomNumberGenerator.GetBytes(24),rotate));
    volatile string token="";
    string fingerprint="";
    public string PairingKey=>token.Length==0 ? "" : fingerprint+"."+token;
    public void Revoke()
    {
        token=Token(true);
        Countdown.Cancel();
    }
    volatile Sharing sharing;
    readonly PcSensors sensors=new();
    readonly EntityCatalog catalog;
    public Sharing Shared=>sharing;
    public async Task Share(Func<Sharing,Sharing> change)
    {
        await gate.WaitAsync();
        try {
            var next=change(sharing);
            next.Save(Folder);
            if(next.HasSensor("download_rate")!=sharing.HasSensor("download_rate") ||
               next.HasSensor("upload_rate")!=sharing.HasSensor("upload_rate")) sensors.ResetNetwork();
            if(!next.HasSensor("gpu_temperature") && !next.HasSensor("gpu_usage")) sensors.Hardware.Close();
            sharing=next;
            Countdown.CancelRevoked();
            if(!next.Output) media.ReadOutputs(false);
            media.Signal();
        } finally {gate.Release();}
    }

    public ShutdownCountdown Countdown {get;}
#if TESTING
    public string? TestNotification;
    public int ShutdownRequests;
    public PowerAction? LastCommand;
#else
    public readonly ShutdownNotice Notice=new();
#endif
    readonly SemaphoreSlim gate=new(1);
    readonly Media media=new();
    static readonly string WindowsOptOut=Path.Combine(Folder,"dynamic.disabled");
    public bool DynamicEnabled {get;private set;}=!File.Exists(WindowsOptOut);
    public async Task EnableDynamic(bool value)
    {
        await gate.WaitAsync();
        try {
            if(value) File.Delete(WindowsOptOut);
            else {
                Directory.CreateDirectory(Folder);
                File.WriteAllText(WindowsOptOut,"1");
            }
            DynamicEnabled=value;
            media.Signal();
        }
        finally {gate.Release();}
    }
    readonly SessionLighting lighting;
    readonly Chroma chroma=new();
    public void DevicesChanged()
    {
        chroma.Invalidate();
        Profiles.Changed();
    }

    public async Task SetVendor(VendorLight light,bool value)
    {
        await light.Enable(value);
        foreach(var other in new[]{Corsair,Aura})
            if(other!=light && other.Enabled) await other.SelectDevice();
    }

    public VendorLight Corsair {get;}
    public VendorLight Razer {get;}
    public VendorLight Aura {get;}
    readonly TaskCompletionSource rgbReady=new(TaskCreationOptions.RunContinuationsAsynchronously);
    public DisplayProfiles Profiles {get;}
    public CustomCommands Custom {get;}
    public Bridge()
    {
#if TESTING
        sharing=Sharing.Load(Folder,true);
        Countdown=new(Folder,(id,_,_,_)=>{TestNotification=id;return true;},_=>TestNotification=null,action=>{
            LastCommand=action;
            if(action==PowerAction.Shutdown) ShutdownRequests++;
        });
#else
        sharing=Sharing.Load(Folder,Media.Enabled);
        Countdown=new(Folder,Notice.Show,Notice.Remove,Notice.Execute);
#endif
#if TESTING
        bool sample=false;
        catalog=new(new EntityCatalog.Control("demo_switch","Demo switch","toggle-switch",s=>s.HasSensor("idle_time"),
            value=>{sample=value;return true;},()=>sample),
            new EntityCatalog.Control("demo_action","Demo action","gesture-tap",s=>s.HasSensor("idle_time"),
            _=>{sample=false;return true;}));
#else
        catalog=new();
#endif
        Profiles=new(Folder,media.Signal);
        Custom=new(Folder,media.Signal);
        var icue=new Icue();
        Corsair=new(Path.Combine(Folder,"icue.enabled"),icue,media.Signal,rgbReady.Task);
        Razer=new(Path.Combine(Folder,"chroma.enabled"),chroma,media.Signal,rgbReady.Task);
        Aura=new(Path.Combine(Folder,"aura.enabled"),new AuraDriver(()=>Corsair.State?.Controlled==true && !icue.ReadyForAura),media.Signal,rgbReady.Task);
        icue.Devices.Conflict=d=>Aura.Enabled && d.Kind is (512 or 1024) ? "Managed by Aura" :
            RgbDevices.Reserved(d,false,Razer.Enabled);
        Aura.Devices!.Conflict=d=>RgbDevices.Reserved(d,Corsair.Enabled,Razer.Enabled);
        lighting=new(WindowsSession.Locked,Corsair,Razer,Aura);
    }

    public void SessionChanged(bool locked)
    {
        _=lighting.Change(session:locked);
        if(sharing.HasSensor("session_state")) media.Signal();
    }

    public void PowerChanged(bool suspend)
    {
        var transition=lighting.Change(sleep:suspend);
        // Windows gives the suspend broadcast a short deadline.
        if(suspend) try {transition.Wait(1150);} catch {}
    }

    volatile bool lockRequested;
    async Task<int> LockSession(Func<bool> allowed)
    {
        if(Countdown.Pending || lockRequested) return 409;
        lockRequested=true;
        bool sent=false;
        try {
            // Never let an unresponsive lighting service prevent a lock.
            try {await lighting.Change(request:true).WaitAsync(TimeSpan.FromMilliseconds(620));} catch {}
            if(!allowed()) return 403;
            if(!LockWorkStation()) return 409;
            sent=true;
            return 204;
        } finally {
            if(sent) _=FinishLock();
            else {
                lockRequested=false;
                _=lighting.Change(request:false);
            }
        }
    }

    async Task FinishLock()
    {
        // LockWorkStation is asynchronous. Allow the notification to arrive,
        // and recover if Windows accepted the call but never locked.
        await Task.Delay(1200);
#if TESTING
        _=lighting.Change(request:false);
#else
        _=lighting.Change(session:WindowsSession.Locked(),request:false);
#endif
        lockRequested=false;
    }

    volatile UnicastIPAddressInformation[] addresses=[];
    void RefreshAddresses()=>addresses=NetworkInterface.GetAllNetworkInterfaces()
        .Where(n=>n.OperationalStatus==OperationalStatus.Up && n.NetworkInterfaceType!=NetworkInterfaceType.Loopback)
        .SelectMany(n=>n.GetIPProperties().UnicastAddresses)
        .Where(a=>a.Address.AddressFamily==AddressFamily.InterNetwork && a.PrefixLength>0).ToArray();

    bool Local(IPAddress? ip)
    {
        if(ip==null) return false;
        if(IPAddress.IsLoopback(ip)) return true;
        return addresses.Any(a=>new System.Net.IPNetwork(
            new IPAddress(a.Address.GetAddressBytes().Zip(a.IPv4Mask.GetAddressBytes(),(x,y)=>(byte)(x&y)).ToArray()),
            a.PrefixLength).Contains(ip));
    }

    async Task<IResult> State()
    {
        long revision=media.Revision;
        var share=sharing;
        bool playerEnabled=Media.Enabled;
        Light? light=null;
        try { if(share.Rgb && DynamicEnabled) light=Lighting.Read(); } catch { }
        JsonElement? player=null;
        object? audioOutput=null;
        if(playerEnabled) {
            try {player=JsonSerializer.Deserialize<JsonElement>(await media.Read(share.Output));}
            catch { }
        } else if(share.Output) {
            var (sources,source)=media.ReadOutputs(true);
            audioOutput=new {sources,source};
        }
        var exposure=new {
            media=playerEnabled, audio_output=share.Output, display_profile=share.Display,
            light=share.Rgb && (DynamicEnabled || Corsair.Enabled || Razer.Enabled || Aura.Enabled),
            cpu=share.Cpu,memory=share.Memory,uptime=share.Uptime,
            shutdown=share.Shutdown,restart=share.Restart,sleep=share.Sleep,@lock=share.Lock,
            sensors=PcSensors.List.ToDictionary(s=>s.Key,s=>share.HasSensor(s.Key)),
            actions=catalog.Exposure(share,false),switches=catalog.Exposure(share,true),
            custom=Custom.Buttons
        };
        return Results.Json(new {revision,exposure,catalog=catalog.Tag,switches=catalog.States(share),sensors=sensors.Read(share),audioOutput,displayProfile=share.Display?Profiles.Refresh():null,
            icue=share.Rgb?Corsair.State:null,chroma=share.Rgb?Razer.State:null,aura=share.Rgb?Aura.State:null,
            playback=playerEnabled?media.Playback:null,audio=playerEnabled,name=Environment.MachineName,
            light,shutdown=playerEnabled && share.Shutdown,media=playerEnabled?player:null,
            cpu=share.Cpu?Metrics.Cpu():null,memory=share.Memory?Metrics.Memory():null,
            uptime=share.Uptime?(long?)(Environment.TickCount64/1000):null});
    }

#if TESTING
    public int LockRequests;
    bool LockWorkStation() {LockRequests++;return true;}
#else
    [DllImport("user32.dll",ExactSpelling=true)]
    static extern bool LockWorkStation();
#endif

    async Task Power(HttpContext ctx,string credential,PowerAction? action,bool player=false,string? customId=null)
    {
        bool Allowed()=>(action.HasValue ? sharing.Allows(action.Value) : sharing.Lock) && (!player || Media.Enabled) && credential==token;
        if(customId==null && !Allowed()) {ctx.Response.StatusCode=404;return;}
        var req=ctx.Request;
        if(!req.HasJsonContentType()) {ctx.Response.StatusCode=415;return;}
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
        deadline.CancelAfter(3000);
        using var json=await JsonDocument.ParseAsync(req.Body,new(){MaxDepth=1},deadline.Token);
        var obj=json.RootElement;
        if(obj.ValueKind!=JsonValueKind.Object || obj.EnumerateObject().Count()!=1 ||
           !obj.TryGetProperty("confirm",out var confirm) || confirm.ValueKind!=JsonValueKind.True)
        {
            ctx.Response.StatusCode=400;
            return;
        }
        ctx.RequestAborted.ThrowIfCancellationRequested();
        if(customId!=null) {
            ctx.Response.StatusCode=Custom.Press(customId,()=>credential==token && !deadline.IsCancellationRequested);
            return;
        }
        if(!action.HasValue) {
            ctx.Response.StatusCode=await LockSession(Allowed);
            return;
        }
        ctx.Response.StatusCode=Countdown.Request(Allowed,command:action.Value,player:player) ? 204 : 409;
    }

    readonly SemaphoreSlim uploads=new(1);
    public async Task MediaChanged()
    {
        await gate.WaitAsync();
        try
        {
            if(!Media.Enabled) { Countdown.CancelRevoked(); media.Dispose(); }
            media.Signal();
        }
        finally {gate.Release();}
    }

    async Task Upload(HttpContext ctx,string credential)
    {
        var req=ctx.Request;
        if(req.ContentLength is not (>0 and <=Clip.Limit)) {ctx.Response.StatusCode=413;return;}
        if(req.ContentType!="application/octet-stream"){ctx.Response.StatusCode=415;return;}
        if(!await uploads.WaitAsync(0)){ctx.Response.StatusCode=429;return;}
        try
        {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
            deadline.CancelAfter(30000);
            byte[] bytes=new byte[(int)req.ContentLength.Value];
            await req.Body.ReadExactlyAsync(bytes,deadline.Token);
            await gate.WaitAsync(deadline.Token);
            try
            {
                if(!Media.Enabled || token!=credential) {ctx.Response.StatusCode=403;return;}
                if(req.Path=="/v1/media/prepare") await media.Prepare(bytes,req.Query["id"].ToString());
                else await media.PlayAudio(bytes,req.Path=="/v1/media/announce");
                ctx.Response.StatusCode=204;
            }
            finally {gate.Release();}
        }
        catch when(!ctx.Response.HasStarted){ctx.Response.StatusCode=400;}
        finally {uploads.Release();}
    }

    async Task Handle(HttpContext ctx)
    {
        ctx.Response.Headers.CacheControl="no-store";
        string credential=token;
        if (!Local(ctx.Connection.RemoteIpAddress) || credential.Length==0 ||
            !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(ctx.Request.Headers.Authorization.ToString()),
            Encoding.ASCII.GetBytes("Bearer "+credential))) {ctx.Response.StatusCode=401;return;}
        if(ctx.Request.Method=="GET" && ctx.Request.Path=="/v1/changes")
        {
            if(!long.TryParse(ctx.Request.Query["since"],out long seen)) {ctx.Response.StatusCode=400;return;}
            await media.Wait(seen,ctx.RequestAborted);
            ctx.Response.StatusCode=204;
            return;
        }
        if(ctx.Request.Method=="POST" &&
           (ctx.Request.Path=="/v1/media/prepare" || ctx.Request.Path=="/v1/media/audio" || ctx.Request.Path=="/v1/media/announce"))
        {
            var limit=ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
            if(limit!=null) limit.MaxRequestBodySize=Clip.Limit;
            if(!Media.Enabled) {ctx.Response.StatusCode=404;return;}
            await Upload(ctx,credential);
            return;
        }
        if(ctx.Request.Method=="POST" && ctx.Request.HasJsonContentType() &&
           (ctx.Request.Path=="/v1/icue" || ctx.Request.Path=="/v1/chroma" || ctx.Request.Path=="/v1/aura"))
        {
            if(!sharing.Rgb) {ctx.Response.StatusCode=404;return;}
            var light=ctx.Request.Path=="/v1/icue" ? Corsair : ctx.Request.Path=="/v1/aura" ? Aura : Razer;
            try {
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
                deadline.CancelAfter(3000);
                using var reader=new StreamReader(ctx.Request.Body);
                var body=await reader.ReadToEndAsync(deadline.Token);
                bool Authorized()=>sharing.Rgb && credential==token && !ctx.RequestAborted.IsCancellationRequested;
                int result=await light.Command(body,Authorized);
                // Older PC RGB clients only send the Corsair and Chroma requests.
                // Follow one source, and keep any direct Aura request idempotent.
                if(result is 204 or 409 && Aura.Enabled && (light==Corsair || light==Razer && !Corsair.Enabled)
                    && !ctx.Request.Headers.ContainsKey("X-DeskLink-Aura") && light.State!=Aura.State) {
                    try {await Aura.Command(body,Authorized);} catch(IOException) {result=409;}
                }
                ctx.Response.StatusCode=result;
            }
            catch {ctx.Response.StatusCode=400;}
            return;
        }
        if(ctx.Request.Method=="POST" && ctx.Request.Path=="/v1/display/profile" && ctx.Request.HasJsonContentType())
        {
            try {
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
                deadline.CancelAfter(3000);
                using var data=await JsonDocument.ParseAsync(ctx.Request.Body,new(){MaxDepth=2},deadline.Token);
                if(!sharing.Display) {ctx.Response.StatusCode=404;return;}
                string name=data.RootElement.GetProperty("value").GetString()??"";
                ctx.Response.StatusCode=Profiles.Switch(name,()=>sharing.Display && credential==token && !ctx.RequestAborted.IsCancellationRequested) ? 204 : 409;
            }
            catch {ctx.Response.StatusCode=400;}
            return;
        }
        if (!await gate.WaitAsync(1000,ctx.RequestAborted)) {ctx.Response.StatusCode=503;return;}
        try
        {
            if(credential!=token) {ctx.Response.StatusCode=401;return;}
            var req=ctx.Request;
            if(req.Method=="GET" && req.Path=="/v1/state")
            {
                // A paired client with offline edits first reads enabled targets,
                // then posts the new colours before releasing saved overrides.
                if(req.Query["rgb"]!="pending") rgbReady.TrySetResult();
                await (await State()).ExecuteAsync(ctx);
            }
            else if(req.Method=="GET" && req.Path=="/v1/entities")
                await Results.Bytes(catalog.Json,"application/json").ExecuteAsync(ctx);
            else if(req.Method=="POST" && (req.Path.StartsWithSegments("/v1/switches",out var entity)
                || req.Path.StartsWithSegments("/v1/actions",out entity)))
            {
                bool toggle=req.Path.StartsWithSegments("/v1/switches");
                if(!req.HasJsonContentType()) {ctx.Response.StatusCode=415;return;}
                if(entity.Value is not {Length:>=2 and <=65} path) {ctx.Response.StatusCode=404;return;}
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
                limit.CancelAfter(3000);
                using var payload=await JsonDocument.ParseAsync(req.Body,new(){MaxDepth=1},limit.Token);
                limit.Token.ThrowIfCancellationRequested();
                ctx.Response.StatusCode=credential!=token ? 403 : catalog.Invoke(sharing,toggle,path[1..],payload.RootElement);
                if(ctx.Response.StatusCode==204) media.Signal();
            }
            else if(req.Method=="POST" && req.Path=="/v1/light" && sharing.Rgb && DynamicEnabled && req.HasJsonContentType())
            {
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
                deadline.CancelAfter(3000);
                using var reader=new StreamReader(req.Body);
                Lighting.Apply(await reader.ReadToEndAsync(deadline.Token));
                ctx.Response.StatusCode=204;
            }
            else if(req.Method=="GET" && Media.Enabled && req.Path=="/v1/media/artwork")
            {
                var image=await media.Artwork(req.Query["id"].ToString());
                if(image is { } img) await Results.Bytes(img.bytes,img.mime).ExecuteAsync(ctx);
                else ctx.Response.StatusCode=404;
            }
            else if(req.Method=="GET" && Media.Enabled && req.Path=="/v1/media/clock")
                await Results.Json(new {ms=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}).ExecuteAsync(ctx);
            else if(req.Method=="POST" && Media.Enabled && req.Path=="/v1/media/transport" && req.HasJsonContentType())
            {
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
                deadline.CancelAfter(3000);
                using var json=await JsonDocument.ParseAsync(req.Body,new(){MaxDepth=1},deadline.Token);
                ctx.Response.StatusCode=await media.Transport(json.RootElement) ? 204 : 409;
            }
            else if(req.Method=="POST" && Media.Enabled && req.Path=="/v1/media/shutdown")
                await Power(ctx,credential,PowerAction.Shutdown,player:true);
            else if(req.Method=="POST" && req.Path.StartsWithSegments("/v1/commands/custom",out var target)
                && target.Value is {Length:33} suffix && Guid.TryParseExact(suffix[1..],"N",out var custom))
                await Power(ctx,credential,null,customId:custom.ToString("N"));
            else if(req.Method=="POST" && req.Path.StartsWithSegments("/v1/commands",out var command)
                && command.Value is "/shutdown" or "/restart" or "/sleep" or "/lock")
                await Power(ctx,credential,command.Value switch {
                    "/restart"=>PowerAction.Restart,"/sleep"=>PowerAction.Sleep,
                    "/shutdown"=>PowerAction.Shutdown,"/lock"=>null,_=>throw new InvalidOperationException()});
            else if(req.Method=="POST" && (req.Path=="/v1/audio/output" || req.Path=="/v1/media/source" && Media.Enabled))
            {
                if(!sharing.Output) {ctx.Response.StatusCode=404;return;}
                if(!req.HasJsonContentType()) {ctx.Response.StatusCode=415;return;}
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
                deadline.CancelAfter(3000);
                using var json=await JsonDocument.ParseAsync(req.Body,new(){MaxDepth=2},deadline.Token);
                var label=json.RootElement.GetProperty("value").GetString();
                ctx.Response.StatusCode=Outputs.Select(label,()=>sharing.Output && credential==token && !deadline.IsCancellationRequested) ? 204 : 409;
                if(ctx.Response.StatusCode==204) media.Signal();
            }
            else if(req.Method=="POST" && Media.Enabled && req.Path.StartsWithSegments("/v1/media",out var action)
                && action.Value is "/play" or "/pause" or "/play_pause" or "/previous" or "/next" or "/stop"
                    or "/mode" or "/session" or "/volume" or "/mute" or "/up" or "/down" or "/shuffle" or "/repeat" or "/seek")
            {
                JsonElement value=default;
                if(action.Value is "/mode" or "/session" or "/volume" or "/mute" or "/seek" or "/shuffle" or "/repeat")
                {
                    if(!req.HasJsonContentType()) {ctx.Response.StatusCode=415;return;}
                    using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
                    deadline.CancelAfter(3000);
                    using var json=await JsonDocument.ParseAsync(req.Body,new(){MaxDepth=2},deadline.Token);
                    value=json.RootElement.GetProperty("value").Clone();
                }
                ctx.Response.StatusCode=await media.Command(action.Value[1..],value) ? 204 : 409;
                if(ctx.Response.StatusCode==204) media.Signal();
            }
            else ctx.Response.StatusCode=404;
        }
        catch when(!ctx.Response.HasStarted) {ctx.Response.StatusCode=400;}
        finally {gate.Release();}
    }

    public async Task Run(Action<string> report,CancellationToken stop)
    {
        while(!stop.IsCancellationRequested)
        try
        {
            await lighting.Current;
            await Task.WhenAll(Corsair.Resume(),Razer.Resume(),Aura.Resume());
            using var cert=X509CertificateLoader.LoadPkcs12(Secret("identity.bin",Generate),null,X509KeyStorageFlags.UserKeySet);
            fingerprint=cert.GetCertHashString(HashAlgorithmName.SHA256);
            token=Token();
            var builder=WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(o=>{
                o.AddServerHeader=false;
                o.Limits.MaxRequestHeadersTotalSize=8192;
                o.Limits.MaxRequestLineSize=1024;
                o.Limits.MaxRequestBodySize=2048;
                o.Limits.MaxConcurrentConnections=16;
                o.Limits.RequestHeadersTimeout=TimeSpan.FromSeconds(5);
                o.Listen(IPAddress.Any,Port,l=>{l.Protocols=Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http1;
                    l.Use(next=>connection=>connection.RemoteEndPoint is IPEndPoint ep && Local(ep.Address) ? next(connection) : Task.CompletedTask);
                    l.UseHttps(t=>{t.ServerCertificate=cert;
                        t.SslProtocols=System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13;
                        t.HandshakeTimeout=TimeSpan.FromSeconds(5);});});
            });
            await using var app=builder.Build();
            app.Run(Handle);
            await app.StartAsync(stop);
            try
            {
                while(!stop.IsCancellationRequested)
                {
                    RefreshAddresses();
                    var ips=addresses.Select(a=>a.Address).Distinct().ToArray();
                    if(ips.Length==0){ report("Waiting for a network");await Task.Delay(5000,stop);continue; }
                    using var dns=new ServiceDiscovery();
                    var profile=new ServiceProfile("DeskLink-"+fingerprint[..12],"_desklink._tcp",Port,ips);
                    profile.AddProperty("id",fingerprint[..24]);
                    profile.AddProperty("version","1");
                    dns.Advertise(profile);
                    dns.Announce(profile);
                    report("Discoverable on your local network");
                    try {
                        do {
                            await Task.Delay(30000,stop);
                            RefreshAddresses();
                        } while(ips.SequenceEqual(addresses.Select(a=>a.Address).Distinct()));
                    } finally {dns.Unadvertise(profile);}
                }
            }
            finally {await app.StopAsync();sensors.Hardware.Close();await Task.WhenAll(Corsair.Close(),Razer.Close(),Aura.Close());media.Dispose();}
        }
        catch when(stop.IsCancellationRequested) {return;}
        catch(Exception ex)
        {
            report(ex.GetBaseException().Message+" · Retrying");
            await Task.Delay(10000,stop);
        }
    }
}

static class Metrics
{
    [DllImport("kernel32")] static extern bool GetSystemTimes(out ulong idle,out ulong kernel,out ulong user);
    [DllImport("kernel32")] static extern bool GlobalMemoryStatusEx([In,Out] uint[] data);
    static ulong total,idle;
    public static double? Cpu()
    {
        if(!GetSystemTimes(out var i,out var k,out var u)) return null;
        var t=k+u;
        double? result=total==0 || t<=total ? null : Math.Round(Math.Clamp(100-100.0*(i-idle)/(t-total),0,100),1);
        (total,idle)=(t,i);
        return result;
    }
    public static uint? Memory()
    {
        uint[] data=new uint[16];
        data[0]=64;
        return GlobalMemoryStatusEx(data)?data[1]:null;
    }
}
