using System.Globalization;
using System.IO.Pipes;
using System.Security.Principal;
using System.Threading.Channels;
using System.Reflection;
using System.Xml;
using System.Xml.Linq;
using System.Diagnostics;

namespace DeskLink;

// Isolate slow or unavailable ASUS service calls from the tray and HTTPS server.
// Inherited anonymous pipes carry only RGB integers and device status.
sealed class AuraDriver(Func<bool>? waitForCorsair=null) : IRgbDriver
{
    Process? worker;
    readonly record struct Output(int Color,int Phase=0,int Level=0);
    Channel<Output>? updates;
    Task? pump;
    CancellationTokenSource? cancel;
    int service,directId;
    bool reconnectBlend;
    volatile string status="Connecting to Aura";
    public string Status=>status;

    static int ServiceId(string name="LightingService")
    {
        var processes=Process.GetProcessesByName(name);
        try {return processes.FirstOrDefault(p=>p.SessionId==0)?.Id ??
            (name=="LightingService" ? throw new IOException() : 0);}
        finally {foreach(var process in processes) process.Dispose();}
    }

    internal static Channel<T> Queue<T>()=>Channel.CreateBounded<T>(new BoundedChannelOptions(1) {
        SingleReader=true,SingleWriter=true,FullMode=BoundedChannelFullMode.DropOldest
    });

    // Keep only the latest slider value. A reply wakes the pump immediately,
    // independently of the periodic service health check.
    internal static async Task Drain<T>(ChannelReader<T> reader,Func<T,Task> send)
    {
        while(await reader.WaitToReadAsync().ConfigureAwait(false)) {
            if(reader.TryRead(out var color)) await send(color).ConfigureAwait(false);
        }
    }

    internal bool Static=>status.StartsWith("Static",StringComparison.Ordinal);
    internal bool Streaming=>status.StartsWith("Direct",StringComparison.Ordinal);
    internal static int Pack(int phase,int level)=>1<<24 | level<<16 | phase;
    public Task Frame(int phase,int level,bool wave)=>wave ? Mix(0,phase,level) : Set(Rainbow.Color(phase,level));
    public Task Mix(int color,int phase,int level)=>Enqueue(new(color,phase,level));
    public Task Set(int color)=>Enqueue(new(color));

    Task Enqueue(Output color)
    {
        if(updates==null) {
            service=ServiceId();
            directId=ServiceId("DeskLinkAura");
            status="Connecting to Aura";
            updates=Queue<Output>();
            cancel=new();
            pump=Run(updates.Reader,directId!=0,cancel.Token);
        }
        if(pump!.IsCompleted || !updates.Writer.TryWrite(color)) throw new IOException();
        return Task.CompletedTask;
    }

    internal static async Task SendDirect(Stream stream,int value,CancellationToken token,bool extended=false)
    {
        var rgb=new byte[]{(byte)value,(byte)(value>>8),(byte)(value>>16)};
        if(extended) rgb=[..rgb,(byte)(value>>24)];
        await stream.WriteAsync(rgb,token);
        var ack=new byte[1];
        await stream.ReadExactlyAsync(ack,token);
        if(ack[0]!=3) throw new IOException("Both ASUS targets must acknowledge the update.");
    }

    internal static byte[] BlendPacket(int rgb,int phase,int level)=>
        [(byte)rgb,(byte)(rgb>>8),(byte)(rgb>>16),(byte)phase,(byte)(phase>>8),(byte)level];

    async Task Run(ChannelReader<Output> reader,bool tryDirect,CancellationToken stop)
    {
        if(tryDirect) {
            // Keep device enumeration out of iCUE's initial RAM discovery.
            // Delay before reading so changes during sign-in are coalesced.
            long start=Environment.TickCount64;
            while(waitForCorsair?.Invoke()==true && Environment.TickCount64-start<60000) {
                status="Waiting for iCUE";
                await Task.Delay(500,stop);
            }
            tryDirect=waitForCorsair?.Invoke()!=true;
        }
        static NamedPipeClientStream Pipe(int version)=>new(".","DeskLink.Aura.RGB."+version,PipeDirection.InOut,
            PipeOptions.Asynchronous,TokenImpersonationLevel.Anonymous);
        using var blend=Pipe(3);
        using var modern=Pipe(2);
        using var legacy=Pipe(1);
        var direct=blend;
        bool cold=true;
        try {
            if(tryDirect) {
                status="Connecting to direct Aura";
                try {
                    // The service owns a single pipe. Closing the previous
                    // session can take over a second while Aura releases COM.
                    int timeout=reconnectBlend ? 5500 : 500;
                    reconnectBlend=false;
                    try {await blend.ConnectAsync(timeout,stop);}
                    catch(TimeoutException) {
                        direct=modern;
                        try {await modern.ConnectAsync(400,stop);}
                        catch(TimeoutException) {
                            direct=legacy;
                            await legacy.ConnectAsync(1000,stop);
                        }
                    }
                }
                catch(Exception ex) when(ex is IOException or TimeoutException or UnauthorizedAccessException) {
                    tryDirect=false;
                }
            }
            await Drain(reader,async value=>{
                stop.ThrowIfCancellationRequested();
                bool wave=value.Level>0;
                int uniform=Rainbow.Overlay(value.Color,value.Phase,value.Level);
                if(tryDirect) {
                    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop);
                    timeout.CancelAfter(cold ? 45000 : 2000);
                    try {
                        if(direct==blend) {
                            reconnectBlend=true;
                            await direct.WriteAsync(BlendPacket(value.Color,value.Phase,value.Level),timeout.Token);
                            var ack=new byte[1];
                            await direct.ReadExactlyAsync(ack,timeout.Token);
                            if(ack[0]!=3) throw new IOException();
                        } else {
                            int old=direct==modern && wave && value.Color==0 ? Pack(value.Phase,value.Level) : uniform;
                            await SendDirect(direct,old,timeout.Token,direct==modern);
                        }
                        cold=false;
                        status=wave && direct==legacy ? "Direct · Update Aura for wave" : "Direct · Motherboard + GPU";
                        return;
                    }
                    catch(Exception ex) when(ex is IOException or OperationCanceledException) {
                        stop.ThrowIfCancellationRequested();
                        direct.Dispose();
                        tryDirect=false;
                    }
                }
                worker??=Process.Start(new ProcessStartInfo(Environment.ProcessPath!,"--aura-worker"){
                    UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardError=true,
                    WorkingDirectory=AppContext.BaseDirectory
                }) ?? throw new IOException();
                await worker.StandardInput.WriteLineAsync(uniform.ToString("X6"));
                string? reply=await worker.StandardError.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15),stop);
                status=reply switch {
                    "1"=>"Static · Motherboard", "2"=>"Static · GPU", "3"=>"Static · Motherboard + GPU", _=>throw new IOException()
                };
            });
        }
        finally {
            using var process=worker;
            worker=null;
            if(process!=null && !process.HasExited) {
                process.StandardInput.Close();
                try {await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));}
                catch(TimeoutException) {if(!process.HasExited) process.Kill();}
            }
        }
    }

    public Task Check()
    {
        if(pump==null || pump.IsCompleted || worker?.HasExited==true ||
           ServiceId()!=service || ServiceId("DeskLinkAura")!=directId) throw new IOException();
        return Task.CompletedTask;
    }

    public async Task Release()
    {
        cancel?.Cancel();
        updates?.Writer.TryComplete();
        if(pump!=null) try {await pump;} catch {}
        cancel?.Dispose();
        cancel=null;
        updates=null;
        pump=null;
    }

    // The generic Aura SDK starts every installed memory HAL even when the
    // enumeration filter excludes memory. The unprivileged fallback uses only LightingService.
    static readonly Guid Mediator=new("95775dc4-77aa-4e94-8cf6-68267eef1856");
    static readonly string ScriptPath=Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.ProgramFilesX86),"LightingService","script","LastScript.xml");

    static XElement Parse(string xml)
    {
        using var reader=XmlReader.Create(new StringReader(xml),new XmlReaderSettings {
            DtdProcessing=DtdProcessing.Prohibit, XmlResolver=null, MaxCharactersInDocument=524288
        });
        return XElement.Load(reader,LoadOptions.PreserveWhitespace);
    }

    internal static (double Hue,double Saturation,double Lightness) Hsl(int color)
    {
        double r=(color&255)/255d, g=((color>>8)&255)/255d, b=((color>>16)&255)/255d;
        double high=Math.Max(r,Math.Max(g,b)), low=Math.Min(r,Math.Min(g,b));
        double delta=high-low, light=(high+low)/2;
        if(delta==0) return (0,0,light);
        double hue=high==r ? (g-b)/delta : high==g ? (b-r)/delta+2 : (r-g)/delta+4;
        return ((hue+6)%6/6,delta/(1-Math.Abs(2*light-1)),light);
    }

    static int Mask(string? type)=>type switch {"Mainboard_Master"=>1,"VGA card"=>2,_=>0};

    internal static (string Script,int Applied) Paint(string script,string devices,int color)
    {
        var live=Parse(devices).Element("devicelist")!.Elements("device")
            .Select(d=>((string?)d.Element("type"),(string?)d.Element("model"))).ToHashSet();
        var root=Parse(script);
        if((string?)root.Element("header")!="AURA_3.0" || (string?)root.Element("app")!="AuraSync")
            throw new InvalidDataException();
        var effects=root.Element("effectList")!.Elements("effect").ToDictionary(e=>(string)e.Attribute("key")!);
        var (h,s,l)=Hsl(color);
        int applied=0;
        foreach(var group in root.Element("viewport")!.Elements("group")) {
            var key=(string)group.Attribute("key")!;
            var members=group.Elements("device").ToArray();
            if(members.Length!=1 || !key.StartsWith("StaticSingleEff",StringComparison.Ordinal)) continue;
            var device=members[0];
            var type=(string?)device.Element("type");
            int mask=Mask(type);
            if(mask==0 || !live.Contains((type,(string?)device.Element("model")))) continue;
            var value=effects[key].Element("initColor")!;
            value.Element("hue")!.Value=h.ToString("F6",CultureInfo.InvariantCulture);
            value.Element("saturation")!.Value=s.ToString("F6",CultureInfo.InvariantCulture);
            value.Element("lightness")!.Value=l.ToString("F6",CultureInfo.InvariantCulture);
            applied|=mask;
        }
        if(applied==0) throw new InvalidDataException("Select Static, Single in Armoury Crate");
        return (root.ToString(SaveOptions.DisableFormatting),applied);
    }

    static string ReadScript()
    {
        if(new FileInfo(ScriptPath).Length is <=0 or >524288) throw new InvalidDataException();
        return File.ReadAllText(ScriptPath);
    }

    // This indexed COM property takes the Aura profile first and the integer value last.
    static void Apply(object service,string xml)=>service.GetType().InvokeMember(
        "SetScript",BindingFlags.SetProperty,null,service,[xml,1]);

    public static void RunWorker()
    {
        if(!Console.IsInputRedirected || !Console.IsErrorRedirected) return;
        object? service=null;
        string? original=null,last=null;
        try {
            while(Console.ReadLine() is {Length:6} input &&
                int.TryParse(input,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out int color)) {
                service??=Activator.CreateInstance(Type.GetTypeFromCLSID(Mediator,true)!)!;
                string devices=((dynamic)service).get_QueryAllDevice();
                var current=ReadScript();
                var (script,mask)=Paint(current,devices,color);
                if(current.Trim()!=last?.Trim()) original=current;
                Apply(service,script);
                last=script;
                Console.Error.WriteLine(mask);
            }
        }
        catch(Exception) {Console.Error.WriteLine("0");}
        finally {
            // A newer Armoury Crate choice belongs to the user. Leave it alone.
            if(service!=null && original!=null && last!=null) {
                try {if(ReadScript().Trim()==last.Trim()) Apply(service,original);} catch {}
            }
        }
    }
}
