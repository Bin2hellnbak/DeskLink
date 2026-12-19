// Separate x86 .NET Framework service. No network, profile parser or tray code.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Threading;
using Microsoft.Win32;

sealed class AuraHost : ServiceBase
{
    const string ServiceId="DeskLinkAura";
    const string Pipe="DeskLink.Aura.RGB.2";
    const string ClassId="{05921124-5057-483E-A037-E9497B523590}";
    static readonly string Owner=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"owner.sid");
    readonly object gate=new object();
    volatile bool stopping;
    Thread thread;
    NamedPipeServerStream endpoint;

    [DllImport("kernel32.dll")] static extern bool SetDefaultDllDirectories(uint flags);

    public static void Main(string[] args)
    {
        // Only the separate, elevated installer runs this branch.
        if(args.Length==1 && args[0]=="--owner") {
            var user=WindowsIdentity.GetCurrent();
            if(!new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator)) throw new UnauthorizedAccessException();
            File.WriteAllText(Owner,user.User.Value);
            return;
        }
        if(!WindowsIdentity.GetCurrent().IsSystem || !SetDefaultDllDirectories(0x1000)) return;
        Run(new AuraHost {ServiceName=ServiceId,AutoLog=false,CanShutdown=true});
    }

    protected override void OnStart(string[] args)
    {
        var owner=new SecurityIdentifier(File.ReadAllText(Owner));
        if(!owner.IsAccountSid()) throw new UnauthorizedAccessException();
        var acl=new PipeSecurity();
        acl.SetAccessRuleProtection(true,false);
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),
            PipeAccessRights.FullControl,AccessControlType.Deny));
        acl.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User,
            PipeAccessRights.FullControl,AccessControlType.Allow));
        acl.AddAccessRule(new PipeAccessRule(owner,PipeAccessRights.ReadWrite,AccessControlType.Allow));
        thread=new Thread(()=>Serve(acl)){IsBackground=true};
        thread.Start();
    }

    protected override void OnStop()
    {
        lock(gate) {
            stopping=true;
            if(endpoint!=null) endpoint.Dispose();
        }
        thread.Join(3000);
    }
    protected override void OnShutdown(){OnStop();}

    void Serve(PipeSecurity acl)
    {
        while(!stopping) {
            try {
                using(var server=new NamedPipeServerStream(Pipe,PipeDirection.InOut,1,
                    PipeTransmissionMode.Byte,PipeOptions.Asynchronous,128,128,acl)) {
                    lock(gate) {
                        if(stopping) return;
                        endpoint=server;
                    }
                    server.WaitForConnection();
                    RunSession(server);
                }
            } catch(Exception) {
                if(!stopping) Thread.Sleep(1000);
            } finally {lock(gate){endpoint=null;}}
        }
    }

    // Fixed RGB or wave phase, brightness and mode only. No commands, filenames,
    // assembly names, XML or device identifiers can come from the client.
    void RunSession(NamedPipeServerStream stream)
    {
        dynamic sdk=null;
        bool owned=false;
        var devices=new List<dynamic>();
        var lights=new List<dynamic>();
        var offsets=new List<int>();
        byte mask=0;
        var rgb=new byte[4];
        try {
            while(!stopping) {
                for(int n=0;n<4;) {
                    int count=stream.Read(rgb,n,4-n);
                    if(count==0) return;
                    n+=count;
                }
                int phase=rgb[0] | rgb[1]<<8;
                if(rgb[3]>1 || (rgb[3]==1 && (phase>=DeskLink.Rainbow.Turn || rgb[2]>100))) return;
                if(sdk==null) {
                    // Use only the machine-installed ASUS COM server in the
                    // protected 64-bit Program Files tree. No private DLL copies.
                    string expected=Path.Combine(Environment.GetEnvironmentVariable("ProgramW6432"),
                        "ASUS","AuraSDK","AuraSdk_x86.dll");
                    string registered=Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Classes\CLSID\"+
                        ClassId+@"\InprocServer32","",null) as string;
                    if(!String.Equals(registered,expected,StringComparison.OrdinalIgnoreCase) ||
                       !File.Exists(expected)) return;
                    sdk=Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid(ClassId),true));
                    foreach(dynamic device in sdk.Enumerate(0u)) {
                        uint type=(uint)device.Type;
                        if(type!=65536 && type!=131072) continue;
                        if(device.Lights.Count<1 || device.Lights.Count>512) continue;
                        int index=0, count=(int)device.Lights.Count;
                        foreach(dynamic led in device.Lights) {
                            lights.Add(led);
                            offsets.Add(index++*DeskLink.Rainbow.Turn/count);
                        }
                        devices.Add(device);
                        mask|=(byte)(type==65536?1:2);
                    }
                    // Never replace the fallback with a partial connection.
                    if(mask!=3 || stopping) return;
                    sdk.SwitchMode();
                    owned=true;
                }
                uint color=(uint)(rgb[0] | rgb[1]<<8 | rgb[2]<<16);
                for(int j=0;j<lights.Count;j++)
                    lights[j].Color=rgb[3]==0 ? color : (uint)DeskLink.Rainbow.Color(phase-offsets[j],rgb[2]);
                foreach(dynamic device in devices) device.Apply();
                stream.WriteByte(mask);
                stream.Flush();
            }
        } finally {
            if(owned) try {sdk.ReleaseControl(0u);} catch {}
            if(sdk!=null) Marshal.FinalReleaseComObject(sdk);
        }
    }
}
