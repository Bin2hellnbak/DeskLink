using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Threading;
using LibreHardwareMonitor.Hardware;

// No listener, user input or command processing. Share one aligned value
// with the installing account. The mapping is destroyed when we stop.
sealed class CpuService : ServiceBase
{
    static readonly string Owner=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"owner.sid");
    readonly ManualResetEvent stop=new ManualResetEvent(false);
    Thread worker;
    [DllImport("kernel32")] static extern bool SetDefaultDllDirectories(uint flags);

    static void Main(string[] args)
    {
        if(!SetDefaultDllDirectories(0xA00)) return;
        var identity=WindowsIdentity.GetCurrent();
        if(args.Length==1 && args[0]=="--owner") {
            if(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                throw new UnauthorizedAccessException();
            File.WriteAllText(Owner,identity.User.Value);
        } else if(identity.IsSystem) Run(new CpuService{ServiceName="DeskLinkCpu",AutoLog=false});
    }

    protected override void OnStart(string[] args)
    {
        var owner=new SecurityIdentifier(File.ReadAllText(Owner));
        if(!owner.IsAccountSid()) throw new UnauthorizedAccessException();
        var acl=new MemoryMappedFileSecurity();
        acl.SetAccessRuleProtection(true,false);
        acl.AddAccessRule(new AccessRule<MemoryMappedFileRights>(WindowsIdentity.GetCurrent().User,
            MemoryMappedFileRights.FullControl,AccessControlType.Allow));
        acl.AddAccessRule(new AccessRule<MemoryMappedFileRights>(owner,
            MemoryMappedFileRights.Read,AccessControlType.Allow));
        var map=MemoryMappedFile.CreateNew(@"Global\DeskLink.Cpu.1",8,MemoryMappedFileAccess.ReadWrite,
            MemoryMappedFileOptions.None,acl,HandleInheritability.None);
        worker=new Thread(()=>Sample(map)){IsBackground=true};
        worker.Start();
    }

    protected override void OnStop() { stop.Set();worker.Join(4000); }

    static float? Temperature(Computer pc)
    {
        var cpus=pc.Hardware.Where(h=>h.HardwareType==HardwareType.Cpu).ToArray();
        foreach(var cpu in cpus) cpu.Update();
        var temps=cpus.SelectMany(h=>h.Sensors).Where(s=>s.SensorType==SensorType.Temperature &&
            s.Value>0 && s.Value<=150).ToArray();
        return temps.Where(s=>s.Name.StartsWith("CPU Core #",StringComparison.Ordinal) ||
            s.Name=="Core Max" || s.Name=="CPU Core Max").Max(s=>s.Value)
            ?? temps.Where(s=>s.Name=="CPU Package" || s.Name=="Core (Tctl/Tdie)" ||
                s.Name=="Core (Tdie)").Max(s=>s.Value);
    }

    void Sample(MemoryMappedFile map)
    {
        using(map)
        using(var view=map.CreateViewAccessor()) {
            while(!stop.WaitOne(0)) {
                Computer pc=null;
                try {
                    pc=new Computer{IsCpuEnabled=true};
                    pc.Open();
                    do {
                        var c=Temperature(pc);
                        if(!c.HasValue) break;
                        long stamp=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                        view.Write(0,(stamp<<16) | (long)Math.Round(c.Value*100));
                    } while(!stop.WaitOne(2000));
                } catch(Exception) { /* Driver temporarily unavailable during boot or resume. */ }
                finally {
                    view.Write(0,0L);
                    try {pc?.Close();} catch(Exception) {}
                }
                if(stop.WaitOne(15000)) break;
            }
        }
    }
}
