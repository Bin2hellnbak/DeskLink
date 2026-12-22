using System.Security.Cryptography;
using System.Text.Json;

// The wire format describes presentation only. The PC owns all routes,
// permissions and handlers. No paths, templates or executable text in discovery.
namespace DeskLink;

sealed class EntityCatalog
{
    public const string Accent="rgb_follow_accent";
    internal sealed record Description(string Name,string? Icon=null,string? Unit=null,
        string? DeviceClass=null,bool Measurement=false);
    internal sealed record Control(string Key,string Name,string Icon,Func<Sharing,bool> Shared,
        Func<bool,bool> Apply,Func<bool?>? Read=null);

    readonly Dictionary<string,Control> buttons=new(),switches=new();
    public readonly byte[] Json;
    public readonly string Tag;
    internal EntityCatalog(params Control[] controls)
    {
        var sensor=PcSensors.List.ToDictionary(s=>s.Key,s=>new Description(s.Name,s.Icon,s.Unit,
            s.DeviceClass,s.Measurement || s.Unit!=null));
        sensor.Add("cpu",new("CPU usage",Unit:"%",Measurement:true));
        sensor.Add("memory",new("Memory usage",Unit:"%",Measurement:true));
        sensor.Add("uptime",new("Uptime",Unit:"s",DeviceClass:"duration",Measurement:true));
        var button=new Dictionary<string,Description> {
            ["shutdown"]=new("Shutdown","power"),["restart"]=new("Restart","restart"),
            ["sleep"]=new("Sleep","power-sleep"),["lock"]=new("Lock","lock")
        };
        var toggles=new Dictionary<string,Description> {
            [Accent]=new("RGB Follow Windows accent colour","palette")
        };
        foreach(var c in controls) {
            if(c.Key.Length is <1 or >64 || !char.IsAsciiLetterLower(c.Key[0]) ||
                c.Key.Any(ch=>!(char.IsAsciiLetterLower(ch) || char.IsAsciiDigit(ch) || ch=='_')) ||
                c.Key.StartsWith("custom_",StringComparison.Ordinal) || button.ContainsKey(c.Key))
                throw new ArgumentException("Invalid or reserved entity key");
            bool toggle=c.Read!=null;
            (toggle?switches:buttons).Add(c.Key,c);
            (toggle?toggles:button).Add(c.Key,new(c.Name,c.Icon));
        }
        Json=JsonSerializer.SerializeToUtf8Bytes(new {version=1,sensor,button,@switch=toggles,
            number=new {fade_time=new {name="RGB effect fade time",icon="timer-outline",unit="s",min=0,max=5,step=0.05m}}},
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Tag=Convert.ToHexString(SHA256.HashData(Json)).ToLowerInvariant();
    }

    public Dictionary<string,bool> Exposure(Sharing share,bool toggle)=>
        (toggle?switches:buttons).ToDictionary(p=>p.Key,p=>p.Value.Shared(share));

    public Dictionary<string,bool?> States(Sharing share)
    {
        var values=new Dictionary<string,bool?>();
        foreach(var control in switches.Values) {
            if(!control.Shared(share)) continue;
            try {values[control.Key]=control.Read!();} catch {values[control.Key]=null;}
        }
        return values;
    }

    public int Invoke(Sharing share,bool toggle,string key,JsonElement body)
    {
        if(!(toggle?switches:buttons).TryGetValue(key,out var control) || !control.Shared(share)) return 404;
        if(body.ValueKind!=JsonValueKind.Object || body.EnumerateObject().Count()!=1 ||
           !body.TryGetProperty(toggle?"value":"confirm",out var arg) ||
           !(arg.ValueKind==JsonValueKind.True || toggle && arg.ValueKind==JsonValueKind.False)) return 400;
        return control.Apply(arg.GetBoolean())?204:409;
    }
}
