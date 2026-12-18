using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DeskLink;

// Keep third-party native hardware plugins out of the tray and HTTPS process.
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
            if(Type.GetTypeFromProgID("Aura.SDK.1")==null) throw new IOException();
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
            deadline=Environment.TickCount64+120000;
            response=worker.StandardError.ReadLineAsync();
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

    internal static int DeviceMask(uint type)=>type switch {0x10000=>1,0x20000=>2,_=>0};

    public static void RunWorker()
    {
        if(!Console.IsInputRedirected || !Console.IsErrorRedirected) return;
        dynamic? sdk=null;
        bool acquired=false;
        try {
            var targets=new List<(dynamic Device,int Mask)>();
            while(Console.ReadLine() is {Length:6} input &&
                uint.TryParse(input,System.Globalization.NumberStyles.HexNumber,null,out uint color)) {
                if(sdk==null) {
                    var type=Type.GetTypeFromProgID("Aura.SDK.1",true)!;
                    sdk=Activator.CreateInstance(type)!;
                    foreach(dynamic device in sdk.Enumerate(0u)) {
                        int mask=DeviceMask((uint)device.Type);
                        if(mask!=0 && device.Lights.Count>0) targets.Add((device,mask));
                    }
                    if(targets.Count==0) return;
                    sdk.SwitchMode();
                    acquired=true;
                }
                int applied=0;
                foreach(var (device,mask) in targets) {
                    foreach(dynamic led in device.Lights) led.Color=color;
                    device.Apply();
                    applied|=mask;
                }
                Console.Error.WriteLine(applied);
            }
        }
        catch(Exception) {Console.Error.WriteLine("0");}
        finally {
            if(sdk!=null) {
                try {if(acquired) sdk.ReleaseControl(0u);} catch {}
                Marshal.FinalReleaseComObject(sdk);
            }
        }
    }
}
