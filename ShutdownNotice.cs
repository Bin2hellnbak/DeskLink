using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppLifecycle;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DeskLink;

sealed class ShutdownNotice
{
    AppNotificationManager? manager;
    public void Register(ShutdownCountdown countdown)
    {
        try {
            var notifications=AppNotificationManager.Default;
            notifications.NotificationInvoked+=(_,args)=>countdown.Respond(args.Argument);
            notifications.Register();
            manager=notifications;
            _=AppInstance.GetCurrent().GetActivatedEventArgs();
        } catch { /* Requests fail safely if Windows notifications are unavailable. */ }
    }

    public bool Show(string id,int seconds,bool preview,PowerAction command)
    {
        if(manager?.Setting!=AppNotificationSetting.Enabled) return false;
        var (noun,verb,button)=command switch {
            PowerAction.Restart=>("restart","restart","Restart now"),
            PowerAction.Sleep=>("sleep","go to sleep","Sleep now"),
            _=>("shutdown","shut down","Shut down now")
        };
        var title=preview ? "Notification preview · No action will run" : $"Home Assistant requested {noun}";
        var unit=seconds==1 ? "second" : "seconds";
        string message=preview ? $"Test only. This notification closes in {seconds} {unit}."
            : $"This PC will {verb} in {seconds} {unit}. Save your work or cancel.";
        var notification=new AppNotification($"""
            <toast scenario="reminder" duration="long">
              <visual><binding template="ToastGeneric">
                <text>{title}</text><text>{message}</text>
              </binding></visual>
              <actions>
                <action content="Cancel {noun}" arguments="cancel={id}" activationType="foreground"/>
                <action content="{button}" arguments="now={id}" activationType="foreground"/>
              </actions>
            </toast>
            """) {Tag=id[..16],Expiration=DateTimeOffset.Now.AddSeconds(seconds+1)};
        manager.Show(notification);
        return notification.Id!=0;
    }

    public async void Remove(string id)
    {
        try {if(manager!=null) await manager.RemoveByTagAsync(id[..16]);} catch {}
    }

    public void Close()
    {
        try {manager?.Unregister();} catch { }
    }

    // Enable only the existing local shutdown privilege, restoring its prior state.
    [StructLayout(LayoutKind.Sequential)]
    struct Privileges {public uint Count,Low,High,Attributes;}
    [DllImport("advapi32.dll",SetLastError=true)]
    static extern bool OpenProcessToken(nint process,uint access,out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool LookupPrivilegeValue(string? system,string name,out long luid);
    [DllImport("advapi32.dll",SetLastError=true)]
    static extern bool AdjustTokenPrivileges(SafeAccessTokenHandle token,bool all,ref Privileges state,uint size,out Privileges previous,out uint length);
    [DllImport("powrprof.dll")]
    [return:MarshalAs(UnmanagedType.U1)]
    static extern bool SetSuspendState(byte hibernate,byte force,byte disableWake);

    static bool Sleep()
    {
        if(!LookupPrivilegeValue(null,"SeShutdownPrivilege",out long id) ||
            !OpenProcessToken(-1,0x28,out var token)) return false;
        using(token) {
            var request=new Privileges {Count=1,Low=(uint)id,High=(uint)(id>>32),Attributes=2};
            if(!AdjustTokenPrivileges(token,false,ref request,16,out var prior,out _) || Marshal.GetLastWin32Error()!=0) return false;
            try {return SetSuspendState(0,0,0);}
            finally {if(prior.Count!=0) AdjustTokenPrivileges(token,false,ref prior,16,out _,out _);}
        }
    }

    public async void Execute(PowerAction action)
    {
        try {
            if(action==PowerAction.Sleep) {
                if(await Task.Run(Sleep).ConfigureAwait(false)) return;
                throw new InvalidOperationException();
            }
            var start=new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"shutdown.exe"))
            {
                UseShellExecute=false,CreateNoWindow=true,ArgumentList={action==PowerAction.Restart ? "/r" : "/s","/t","0"}
            };
            using var process=System.Diagnostics.Process.Start(start);
            if(process!=null) {
                await process.WaitForExitAsync().ConfigureAwait(false);
                if(process.ExitCode==0) return;
            }
        } catch {}
        try {manager?.Show(new AppNotification("<toast><visual><binding template=\"ToastGeneric\"><text>Windows could not complete the power request</text></binding></visual></toast>"));} catch {}
    }
}
