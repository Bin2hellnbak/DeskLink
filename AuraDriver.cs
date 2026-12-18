using System.Globalization;
using System.Reflection;
using System.Xml;
using System.Xml.Linq;
using System.Diagnostics;

namespace DeskLink;

// Isolate slow or unavailable ASUS service calls from the tray and HTTPS server.
// Inherited anonymous pipes carry only RGB integers and device status.
sealed class AuraDriver : IRgbDriver
{
    Process? worker;
    Task<string?>? response;
    long deadline;
    int? pending;
    int service;
    public string Status {get;private set;}="Connecting to Aura";

    static int ServiceId()
    {
        var processes=Process.GetProcessesByName("LightingService");
        try {return processes.FirstOrDefault()?.Id ?? throw new IOException();}
        finally {foreach(var process in processes) process.Dispose();}
    }

    public async Task Set(int color)
    {
        if(worker==null) {
            service=ServiceId();
            worker=Process.Start(new ProcessStartInfo(Environment.ProcessPath!,"--aura-worker"){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardError=true,
                WorkingDirectory=AppContext.BaseDirectory
            }) ?? throw new IOException();
            Status="Connecting to Aura";
        }
        pending=color;
        await Check();
    }

    public async Task Check()
    {
        if(worker==null || worker.HasExited || ServiceId()!=service) throw new IOException();
        if(response!=null) {
            if(!response.IsCompleted && Environment.TickCount64<deadline) return;
            Status=await response.WaitAsync(TimeSpan.FromSeconds(1)) switch {
                "1"=>"Motherboard", "2"=>"GPU", "3"=>"Motherboard + GPU", _=>throw new IOException()
            };
            response=null;
        }
        if(pending is int color) {
            await worker.StandardInput.WriteLineAsync(color.ToString("X6"));
            pending=null;
            deadline=Environment.TickCount64+15000;
            response=worker.StandardError.ReadLineAsync();
            // Drain normal replies immediately so a rapid second colour does
            // not wait for the next health check. Cold starts stay asynchronous.
            if(await Task.WhenAny(response,Task.Delay(350))==response) await Check();
        }
    }

    public async Task Release()
    {
        using var process=worker;
        worker=null;
        response=null;
        pending=null;
        if(process==null || process.HasExited) return;
        process.StandardInput.Close();
        try {await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));}
        catch(TimeoutException) {if(!process.HasExited) process.Kill();}
    }

    // The generic Aura SDK starts every installed memory HAL even when the
    // enumeration filter excludes memory. Talk only to the running service.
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
