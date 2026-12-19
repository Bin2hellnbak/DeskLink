using Microsoft.Win32;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Windows.UI.ViewManagement;

namespace DeskLink;

sealed class PcSensors
{
    internal sealed record Sensor(string Group,string Key,string Name,string Detail,string Icon,
        string? Unit=null,string? DeviceClass=null,bool Measurement=false);
    public readonly HardwareReadings Hardware=new();
    public static readonly Sensor[] List=[
        new("Hardware","cpu_temperature","CPU temperature","Hottest core or package (°C) · DeskLink CPU service","thermometer","°C","temperature"),
        new("Hardware","gpu_temperature","GPU temperature","First NVIDIA GPU (°C)","thermometer","°C","temperature"),
        new("Hardware","gpu_usage","GPU usage","First NVIDIA GPU utilisation (%)","expansion-card","%"),
        new("Personalisation","accent_color","Windows accent colour","Hex colour used by Windows","palette"),
        new("Personalisation","windows_theme","Windows theme","Light or dark system interface","theme-light-dark"),
        new("Personalisation","app_theme","App theme","Default light or dark mode for apps","application"),
        new("Session","session_state","Session state","Locked or unlocked","lock"),
        new("Session","idle_time","Idle time","Seconds since keyboard or mouse input","timer-outline","s","duration"),
        new("Memory and storage","memory_used","Memory used","Physical RAM in use (GiB)","memory","GiB","data_size"),
        new("Memory and storage","memory_available","Memory available","Available physical RAM (GiB)","memory","GiB","data_size"),
        new("Memory and storage","disk_usage","System drive usage","Windows drive space used (%)","harddisk","%"),
        new("Memory and storage","disk_free","System drive free space","Free space on the Windows drive (GiB)","harddisk","GiB","data_size"),
        new("Network","download_rate","Download speed","Incoming Ethernet and Wi-Fi traffic (Mbit/s)","download-network","Mbit/s","data_rate"),
        new("Network","upload_rate","Upload speed","Outgoing Ethernet and Wi-Fi traffic (Mbit/s)","upload-network","Mbit/s","data_rate"),
        new("Displays","display_count","Display count","Active Windows desktop monitors","monitor-multiple",Measurement:true),
        new("Displays","display_resolution","Primary resolution","Width × height in pixels","monitor"),
        new("Displays","refresh_rate","Primary refresh rate","Windows display frequency (Hz)","monitor","Hz","frequency"),
        new("Power","power_source","Power source","AC power or battery","power-plug"),
        new("Power","battery_level","Battery level","Remaining charge on supported PCs (%)","battery","%","battery"),
        new("Power","battery_status","Battery status","Charging, discharging or disconnected","battery-charging")
    ];

    [StructLayout(LayoutKind.Sequential)]
    struct LastInput {public uint Size,Time;}
    [DllImport("user32")] static extern bool GetLastInputInfo(ref LastInput info);
    [DllImport("user32")] static extern int GetSystemMetrics(int index);
    [StructLayout(LayoutKind.Explicit,Size=220)]
    struct DisplayMode
    {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(172)] public uint Width;
        [FieldOffset(176)] public uint Height;
        [FieldOffset(184)] public uint Frequency;
    }
    [DllImport("user32",ExactSpelling=true)]
    static extern bool EnumDisplaySettingsW(nint device,int mode,ref DisplayMode value);
    [StructLayout(LayoutKind.Sequential)]
    struct PowerInfo {public byte AC,Flags,Percent,Saver;public uint Remaining,Full;}
    [DllImport("kernel32")] static extern bool GetSystemPowerStatus(out PowerInfo status);
    [DllImport("kernel32")] static extern bool GlobalMemoryStatusEx([In,Out] uint[] data);

    public static string Accent()
    {
        var c=new UISettings().GetColorValue(UIColorType.Accent);
        return $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    }

    static string? Theme(string setting)=>Registry.GetValue(
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",setting,null)
        switch {0=>"Dark",1=>"Light",_=>null};

    static double GiB(ulong bytes)=>Math.Round(bytes/1073741824d,2);

    // Counters are sampled by the existing HA state request, with no background sampler.
    Dictionary<string,(long Rx,long Tx)>? prior;
    long sampled;
    (double? Rx,double? Tx) rate;

    public void ResetNetwork()
    {
        prior=null;
        rate=default;
    }

    void SampleNetwork()
    {
        long now=Environment.TickCount64;
        if(prior!=null && now-sampled<1000) return;
        var next=new Dictionary<string,(long Rx,long Tx)>();
        long rx=0,tx=0;
        bool matched=false;
        foreach(var nic in NetworkInterface.GetAllNetworkInterfaces()) {
            if(nic.OperationalStatus!=OperationalStatus.Up ||
               nic.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 or
                NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.FastEthernetT)) continue;
            try {
                var counts=nic.GetIPStatistics();
                var current=next[nic.Id]=(counts.BytesReceived,counts.BytesSent);
                if(prior!=null && prior.TryGetValue(nic.Id,out var last) &&
                    current.Item1>=last.Rx && current.Item2>=last.Tx) {
                    rx+=current.Item1-last.Rx;
                    tx+=current.Item2-last.Tx;
                    matched=true;
                }
            } catch(NetworkInformationException) {}
        }
        double Mbps(long bytes)=>Math.Round(bytes*0.008/(now-sampled),3);
        rate=matched && now-sampled<=60000?(Mbps(rx),Mbps(tx)):default;
        prior=next;
        sampled=now;
    }

    public Dictionary<string,object?> Read(Sharing share)
    {
        var values=new Dictionary<string,object?>();
        if(share.Sensors is not {Length:>0}) return values;
        uint[]? ram=null;
        DriveInfo? drive=null;
        DisplayMode display=new(){Size=220};
        PowerInfo power=default;
        bool powerRead=false,displayRead=false,networkRead=false;
        foreach(var sensor in List) {
            var key=sensor.Key;
            if(!share.HasSensor(key)) continue;
            object? value=null;
            try {
                switch(key) {
                    case "cpu_temperature": value=HardwareReadings.CpuTemperature();break;
                    case "gpu_temperature": value=Hardware.Gpu(false);break;
                    case "gpu_usage": value=Hardware.Gpu(true);break;
                    case "accent_color": value=Accent();break;
                    case "windows_theme": value=Theme("SystemUsesLightTheme");break;
                    case "app_theme": value=Theme("AppsUseLightTheme");break;
                    case "session_state": value=WindowsSession.Locked() switch {true=>"Locked",false=>"Unlocked",null=>null};break;
                    case "idle_time":
                        LastInput input=new(){Size=8};
                        if(GetLastInputInfo(ref input)) value=unchecked((uint)Environment.TickCount-input.Time)/1000;
                        break;
                    case "memory_used": case "memory_available":
                        if(ram==null) {
                            var data=new uint[16];data[0]=64;
                            if(!GlobalMemoryStatusEx(data)) break;
                            ram=data;
                        }
                        ulong total=ram[2]|(ulong)ram[3]<<32,free=ram[4]|(ulong)ram[5]<<32;
                        value=GiB(key=="memory_used"?total-free:free);
                        break;
                    case "disk_free": case "disk_usage":
                        drive??=new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
                        value=key=="disk_free"?GiB((ulong)drive.TotalFreeSpace):
                            Math.Round(100-100d*drive.TotalFreeSpace/drive.TotalSize,1);
                        break;
                    case "download_rate": case "upload_rate":
                        if(!networkRead) {SampleNetwork();networkRead=true;}
                        value=key=="download_rate"?rate.Rx:rate.Tx;
                        break;
                    case "display_count": value=GetSystemMetrics(80);break;
                    case "display_resolution": case "refresh_rate":
                        if(!displayRead && !EnumDisplaySettingsW(0,-1,ref display)) break;
                        displayRead=true;
                        if(key=="display_resolution") value=$"{display.Width} × {display.Height}";
                        else if(display.Frequency>1) value=display.Frequency;
                        break;
                    case "power_source": case "battery_level": case "battery_status":
                        if(!powerRead && !GetSystemPowerStatus(out power)) break;
                        powerRead=true;
                        if(key=="power_source") value=power.AC switch {0=>"Battery",1=>"AC",_=>null};
                        else if(power.Flags!=255) {
                            bool present=(power.Flags&128)==0;
                            if(key=="battery_status") value=!present?"No battery":(power.Flags&8)!=0?"Charging":
                                power.AC==0?"Discharging":power.Percent==100?"Full":"Not charging";
                            else if(present && power.Percent<=100) value=power.Percent;
                        }
                        break;
                }
            } catch { /* One unavailable provider does not affect other entities. */ }
            values[key]=value;
        }
        return values;
    }
}
