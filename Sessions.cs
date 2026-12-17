using System.Text.Json;
using Windows.Media.Control;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using Manager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;

namespace DeskLink;

sealed partial class Media
{
    const string Auto="Automatic", Local="DeskLink";
    string selection=Auto;
    Session? pinned;
    Clip? track, announcement;
    MMDevice? monitor;
    MMDeviceEnumerator? endpoints;
    OutputEvents? outputEvents;

    // Never enumerate devices on a Core Audio callback thread. Wake the
    // existing change listener and let the next snapshot read the new list.
    internal sealed class OutputEvents(Action signal) : IMMNotificationClient
    {
        public void OnDefaultDeviceChanged(DataFlow flow,Role role,string id)
        {
            if(flow==DataFlow.Render && role!=Role.Communications) signal();
        }
        public void OnDeviceAdded(string id)=>signal();
        public void OnDeviceRemoved(string id)=>signal();
        public void OnDeviceStateChanged(string id,DeviceState state)=>signal();
        public void OnPropertyValueChanged(string id,PropertyKey key)=>signal();
    }

    void WatchOutputs()
    {
        if(endpoints!=null) return;
        var devices=new MMDeviceEnumerator();
        try
        {
            var events=new OutputEvents(Signal);
            System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(devices.RegisterEndpointNotificationCallback(events));
            outputEvents=events;
            endpoints=devices;
        }
        catch {devices.Dispose();throw;}
    }

    void UnwatchOutputs()
    {
        if(endpoints==null) return;
        try {endpoints.UnregisterEndpointNotificationCallback(outputEvents!);} catch {}
        endpoints.Dispose();
        endpoints=null;
        outputEvents=null;
    }
#if TESTING
    internal OutputEvents? Notifications=>outputEvents;
#endif
    TaskCompletionSource changed=new(TaskCreationOptions.RunContinuationsAsynchronously);
    long revision=1;
    public long Revision=>Interlocked.Read(ref revision);
    public void Signal()
    {
        Interlocked.Increment(ref revision);
        Interlocked.Exchange(ref changed,new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
    }

    public async Task Wait(long seen,CancellationToken token)
    {
        var pending=Volatile.Read(ref changed).Task;
        if(seen!=Revision) return;
        try {await pending.WaitAsync(TimeSpan.FromSeconds(14),token);}
        catch(TimeoutException){}
    }

    void OnVolume(AudioVolumeNotificationData _) => Signal();
    void OnPlayback(Session s,PlaybackInfoChangedEventArgs args)=>Signal();
    void OnManager(Manager sender,CurrentSessionChangedEventArgs args)=>Signal();
    void OnList(Manager sender,SessionsChangedEventArgs args)=>Signal();

    void MonitorVolume(MMDevice device)
    {
        if(monitor?.ID==device.ID) return;
        Unwatch();
        using var devices=new MMDeviceEnumerator();
        monitor=devices.GetDevice(device.ID);
        monitor.AudioEndpointVolume.OnVolumeNotification+=OnVolume;
    }
    void Unwatch()
    {
        if(monitor==null) return;
        try {monitor.AudioEndpointVolume.OnVolumeNotification-=OnVolume;} catch {}
        monitor.Dispose();
        monitor=null;
    }

    async Task SessionsReady()
    {
        if(manager!=null) return;
        manager=await Manager.RequestAsync();
        manager.CurrentSessionChanged+=OnManager;
        manager.SessionsChanged+=OnList;
    }

    Dictionary<string,Session> Sessions()
    {
        var result=new Dictionary<string,Session>(StringComparer.OrdinalIgnoreCase);
        if(manager==null) return result;
        foreach(var s in manager.GetSessions())
        {
            var label=Path.GetFileName(s.SourceAppUserModelId).Split('!')[0].Split('_')[0];
            if(label.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)) label=label[..^4];
            if(label.Length==0) label="Player";
            if(label.Length>80) label=label[..80];
            string name=label;
            for(int n=2;result.ContainsKey(name) || name==Auto || name==Local;n++) name=$"{label} ({n})";
            result.Add(name,s);
        }
        return result;
    }

    void Cleanup()
    {
        if(prepared!=null && Environment.TickCount64>=expires) DiscardPrepared();
        if(announcement?.Finished==true){announcement.Dispose();announcement=null;Mix();}
        if(track?.Finished==true)
        {
            ended=trackId;trackId=null;
            track.Dispose();track=null;
            if(selection==Local) selection=Auto;
        }
    }

    public async Task PlayAudio(byte[] bytes,bool announce)
    {
        var next=new Clip();
        try {await next.Load(bytes,Signal);}
        catch {next.Dispose();throw;}
        if(announce){announcement?.Dispose();announcement=next;}
        else {track?.Dispose();track=next;selection=Local;pinned=null;trackId=ended=null;}
        Mix();
        next.Play();
        Signal();
    }

    bool Pick(string? name)
    {
        if(name==null) return false;
        if(name==Auto || (name==Local && track!=null)) pinned=null;
        else if(Sessions().TryGetValue(name,out var target)) pinned=target;
        else return false;
        selection=name;
        Signal();
        return true;
    }

    public void Dispose()
    {
        Detach();
        if(manager!=null)
        {
            manager.CurrentSessionChanged-=OnManager;
            manager.SessionsChanged-=OnList;
            manager=null;
        }
        UnwatchOutputs();
        Unwatch();
        DiscardPrepared();
        ended=trackId=null;
        track?.Dispose();track=null;
        announcement?.Dispose();announcement=null;
        selection=Auto;pinned=null;
    }
}
