using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppLifecycle;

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

    public bool Show(string id,int seconds,bool preview)
    {
        if(manager?.Setting!=AppNotificationSetting.Enabled) return false;
        var title=preview ? "Shutdown preview · No shutdown will occur" : "Home Assistant requested a shutdown";
        var unit=seconds==1 ? "second" : "seconds";
        string message=preview ? $"Test only. This notification closes in {seconds} {unit}."
            : $"This PC will shut down in {seconds} {unit}. Save your work or cancel shutdown.";
        var notification=new AppNotification($"""
            <toast scenario="reminder" duration="long">
              <visual><binding template="ToastGeneric">
                <text>{title}</text><text>{message}</text>
              </binding></visual>
              <actions>
                <action content="Cancel shutdown" arguments="cancel={id}" activationType="foreground"/>
                <action content="Shut down now" arguments="now={id}" activationType="foreground"/>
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

    public async void Shutdown()
    {
        try {
            var start=new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"shutdown.exe"))
            {
                UseShellExecute=false,CreateNoWindow=true,ArgumentList={"/s","/t","0"}
            };
            using var process=System.Diagnostics.Process.Start(start);
            if(process!=null) {
                await process.WaitForExitAsync().ConfigureAwait(false);
                if(process.ExitCode==0) return;
            }
        } catch {}
        try {manager?.Show(new AppNotification("<toast><visual><binding template=\"ToastGeneric\"><text>Windows could not start shutdown</text></binding></visual></toast>"));} catch {}
    }
}
