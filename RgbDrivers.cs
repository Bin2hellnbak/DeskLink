using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace DeskLink;

interface IRgbDriver
{
    Task Set(int color);
    Task Release();
    Task Check() => Task.CompletedTask;
}

sealed class Chroma : IRgbDriver
{
    const string Endpoint="http://localhost:54235/razer/chromasdk";
    static readonly string[] Devices=["keyboard","mouse","headset","mousepad","keypad","chromalink"];
    static readonly HttpClient Client=new(new HttpClientHandler {
        UseProxy=false,AllowAutoRedirect=false,UseCookies=false
    }) {Timeout=TimeSpan.FromSeconds(2),MaxResponseContentBufferSize=16384};
    string? session;

    internal static string Validate(string? address)
    {
        // Accept only Chroma's per-app loopback port. Reconstruct the entire URL.
        if(!Uri.TryCreate(address,UriKind.Absolute,out var uri) || uri.Port<1024 ||
           address!=$"http://localhost:{uri.Port}/chromasdk") throw new IOException();
        return address;
    }

    public async Task Set(int color)
    {
        if(session==null)
        {
            using var registration=await Client.PostAsJsonAsync(Endpoint,new {
                title="DeskLink",description="Local RGB control",category="application",
                author=new {name="DeskLink",contact="https://github.com/Bin2hellnbak/DeskLink"},
                device_supported=Devices
            });
            var info=await registration.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>();
            session=Validate(info.GetProperty("uri").GetString());
        }
        async Task<bool> Paint(string device)
        {
            using var reply=await Client.PutAsJsonAsync(session+"/"+device,new { effect="CHROMA_STATIC",param=new {color} });
            if(!reply.IsSuccessStatusCode) return false;
            var result=await reply.Content.ReadFromJsonAsync<JsonElement>();
            return result.GetProperty("result").GetInt32()==0;
        }
        if(!(await Task.WhenAll(Devices.Select(Paint))).Any(ok=>ok)) throw new IOException();
    }

    public async Task Check()
    {
        using var reply=await Client.PutAsync(session+"/heartbeat",null);
        var result=await reply.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>();
        if(!result.TryGetProperty("tick",out _)) throw new IOException();
    }

    public async Task Release()
    {
        string? url=session;
        session=null;
        if(url!=null) using(await Client.DeleteAsync(url)) {}
    }
}

// Corsair iCUE SDK 4.0.84 x64. A single SDK connection owns a shared layer.
interface IReconnectableRgb : IRgbDriver
{
    bool Listening {get;}
    bool Online {get;}
    int Revision {get;}
}

sealed class Icue : IReconnectableRgb
{
    const string Dll="iCUESDK.x64_2019.dll";
    const string Digest="D72FD819B91FD1D3B0C3DB2EA17A47DCFE3B38E26269AA967ECFEE10D2E93884";
    [StructLayout(LayoutKind.Sequential,Size=396)]
    struct Device { public uint Type; public byte Id; } // type, 3 x char[128], 2 x int
    [StructLayout(LayoutKind.Sequential)]
    struct Position { public uint Id; public double X,Y; }
    [StructLayout(LayoutKind.Sequential)]
    struct Led { public uint Id; public byte R,G,B,A; }
    delegate void Changed(nint context,nint data);
    static TaskCompletionSource? ready;
    static volatile int state;
    static int revision,session;
    int? subscribed;
    volatile int memorySession;
    long firstWrite;
    public bool ReadyForAura {
        get {
            long first=Interlocked.Read(ref firstWrite);
            return Online && first>0 && (memorySession==Volatile.Read(ref session) ||
                Environment.TickCount64-first>=15000);
        }
    }
    public bool Listening=>connected;
    public bool Online=>state==6;
    public int Revision=>Volatile.Read(ref revision);
    // Callbacks run on the SDK thread. Defer all writes to the serialized light monitor.
    static readonly Changed DeviceChanged=(_,data)=>{
        if(Marshal.ReadInt32(data)==1) Interlocked.Increment(ref revision);
    };
    static readonly Changed Callback=(_,data)=>{
        state=Marshal.ReadInt32(data);
        Interlocked.Increment(ref revision);
        if(state==6) {Interlocked.Increment(ref session);ready?.TrySetResult();}
        if(state==4) ready?.TrySetException(new IOException());
    };
    bool connected;
    const DllImportSearchPath Safe=DllImportSearchPath.AssemblyDirectory|DllImportSearchPath.System32;
    [DllImport(Dll),DefaultDllImportSearchPaths(Safe)] static extern int CorsairConnect(Changed callback,nint context);
    [DllImport(Dll),DefaultDllImportSearchPaths(Safe)] static extern int CorsairDisconnect();
    [DllImport(Dll),DefaultDllImportSearchPaths(Safe)] static extern int CorsairSubscribeForEvents(Changed callback,nint context);
    [DllImport(Dll),DefaultDllImportSearchPaths(Safe)] static extern int CorsairUnsubscribeFromEvents();
    [DllImport(Dll),DefaultDllImportSearchPaths(Safe)] static extern int CorsairGetDevices(ref int filter,int capacity,[Out] Device[] devices,out int count);
    [DllImport(Dll),DefaultDllImportSearchPaths(Safe)] static extern int CorsairGetLedPositions(nint id,int capacity,[Out] Position[] positions,out int count);
    [DllImport(Dll),DefaultDllImportSearchPaths(Safe)] static extern int CorsairSetLedColors(nint id,int count,Led[] colors);

    async Task Connect()
    {
        using var file=File.OpenRead(Path.Combine(AppContext.BaseDirectory,Dll));
        if(Convert.ToHexString(SHA256.HashData(file))!=Digest) throw new IOException();
        ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
        if(CorsairConnect(Callback,0)!=0) throw new IOException();
        connected=true;
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(3));
    }

    public async Task Set(int color)
    {
        if(!connected) await Connect();
        if(!Online) throw new IOException();
        int current=Volatile.Read(ref session);
        if(subscribed!=current && CorsairSubscribeForEvents(DeviceChanged,0)==0)
            subscribed=current;
        var devices=new Device[64];
        int filter=-1;
        if(CorsairGetDevices(ref filter,devices.Length,devices,out int count)!=0 || count is <1 or >64)
            throw new IOException();
        var positions=new Position[512];
        var leds=new Led[positions.Length];
        var handle=GCHandle.Alloc(devices,GCHandleType.Pinned);
        int applied=0;
        try
        {
            for(int i=0;i<count;i++)
            {
                // Mainboard and graphics lighting are managed separately via Aura.
                if(devices[i].Type is 512 or 1024) continue;
                nint id=handle.AddrOfPinnedObject()+i*Marshal.SizeOf<Device>()+4;
                if(CorsairGetLedPositions(id,positions.Length,positions,out int length)!=0 || length is <1 or >512) continue;
                for(int j=0;j<length;j++)
                    leds[j]=new(){Id=positions[j].Id,R=(byte)color,G=(byte)(color>>8),B=(byte)(color>>16),A=255};
                if(CorsairSetLedColors(id,length,leds)==0) {
                    applied++;
                    if(devices[i].Type==128) memorySession=current;
                }
            }
        }
        finally { handle.Free(); }
        if(applied==0) throw new IOException();
        Interlocked.CompareExchange(ref firstWrite,Environment.TickCount64,0);
    }

    public Task Release()
    {
        if(connected)
        {
            if(subscribed.HasValue) CorsairUnsubscribeFromEvents();
            subscribed=null;
            CorsairDisconnect();
        }
        Interlocked.Exchange(ref firstWrite,0);
        connected=false;
        ready=null;
        state=0;
        return Task.CompletedTask;
    }
}

