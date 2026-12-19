using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace DeskLink;

static class Outputs
{
    // Windows exposes default endpoint reads through MMDeviceEnumerator. Switching
    // uses the undocumented IPolicyConfig interface. Preserve the vtable order.
    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        void GetMixFormat();
        void GetDeviceFormat();
        void ResetDeviceFormat();
        void SetDeviceFormat();
        void GetProcessingPeriod();
        void SetProcessingPeriod();
        void GetShareMode();
        void SetShareMode();
        void GetPropertyValue();
        void SetPropertyValue();
        void SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, Role role);
    }

    internal static Dictionary<string,string> Labels(IEnumerable<(string name,string id)> devices)
    {
        var result=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var (name,id) in devices.OrderBy(d=>d.name,StringComparer.OrdinalIgnoreCase)
                                       .ThenBy(d=>d.id,StringComparer.Ordinal))
        {
            string label=string.IsNullOrWhiteSpace(name) ? "Audio output" : name.Trim();
            string candidate=label;
            int number=2;
            while(!result.TryAdd(candidate,id)) candidate=$"{label} ({number++})";
        }
        return result;
    }

    static Dictionary<string,string> Active(MMDeviceEnumerator devices)
    {
        var list=new List<(string,string)>();
        foreach(var endpoint in devices.EnumerateAudioEndPoints(DataFlow.Render,DeviceState.Active))
        {
            using(endpoint)
            {
                try { list.Add((endpoint.FriendlyName,endpoint.ID)); }
                catch(COMException) { /* Endpoint removed during enumeration. */ }
            }
        }
        return Labels(list);
    }

    static string? Default(MMDeviceEnumerator devices,Role role)
    {
        if(!devices.HasDefaultAudioEndpoint(DataFlow.Render,role)) return null;
        using var device=devices.GetDefaultAudioEndpoint(DataFlow.Render,role);
        return device.ID;
    }

    public static (string[] sources,string? source) Read()
    {
        using var devices=new MMDeviceEnumerator();
        var labels=Active(devices);
        var current=Default(devices,Role.Multimedia);
        return (labels.Keys.ToArray(),labels.FirstOrDefault(pair=>pair.Value==current).Key);
    }

    public static bool Select(string? label,Func<bool>? allowed=null)
    {
        if(string.IsNullOrWhiteSpace(label)) return false;
        using var devices=new MMDeviceEnumerator();
        // Only accept a currently available local output, never a caller-provided endpoint ID.
        if(!Active(devices).TryGetValue(label,out var id)) return false;
        var console=Default(devices,Role.Console);
        var type=Type.GetTypeFromCLSID(new Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9"),true)!;
        var policy=(IPolicyConfig)Activator.CreateInstance(type)!;
        try
        {
            if(!(allowed?.Invoke() ?? Media.Enabled)) return false;
            if(console!=id) policy.SetDefaultEndpoint(id,Role.Console);
            try { policy.SetDefaultEndpoint(id,Role.Multimedia); }
            catch {
                if(console!=null && console!=id) policy.SetDefaultEndpoint(console,Role.Console);
                throw;
            }
            return true;
        }
        finally { Marshal.ReleaseComObject(policy); }
    }
}
