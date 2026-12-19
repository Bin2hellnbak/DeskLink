using Windows.Media;
using Windows.Media.Control;
using Windows.Storage.Streams;
using System.Text.Json;
using NAudio.CoreAudioApi;
using Manager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;

namespace DeskLink;

sealed partial class Media : IDisposable
{
    static readonly string Flag = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DeskLink","media.enabled");
    public static volatile bool Enabled = File.Exists(Flag);
    public static void Enable(bool value)
    {
        if (value) {
            Directory.CreateDirectory(Path.GetDirectoryName(Flag)!);
            File.WriteAllText(Flag,"1");
        } else File.Delete(Flag);
        Enabled=value;
    }

    Manager? manager;
    Session? current;
    int dirty=1;
    string title="",artist="",album="";
    IRandomAccessStreamReference? thumbnail;
    string? artwork;
    void Changed(Session sender, MediaPropertiesChangedEventArgs args) { Interlocked.Exchange(ref dirty,1); Signal(); }

    // Resolve the default output on each operation to follow headphone and speaker changes.
    (float level,bool muted) Audio(string action="read",JsonElement value=default)
    {
        using var devices=new MMDeviceEnumerator();
        using var device=devices.GetDefaultAudioEndpoint(DataFlow.Render,Role.Multimedia);
        var output=device.AudioEndpointVolume;
        if(action=="read") try {MonitorVolume(device);} catch {Unwatch();}
        switch(action)
        {
            case "volume":
                var level=value.GetSingle();
                if(!float.IsFinite(level) || level<0 || level>1) throw new JsonException();
                output.MasterVolumeLevelScalar=level;
                break;
            case "mute": output.Mute=value.GetBoolean(); break;
            case "up": case "down":
                output.MasterVolumeLevelScalar=Math.Clamp(output.MasterVolumeLevelScalar+(action=="up"?.05f:-.05f),0,1);
                break;
        }
        return (output.MasterVolumeLevelScalar,output.Mute);
    }

    public async Task<(byte[] bytes,string mime)?> Artwork(string id)
    {
        if (!Enabled || id!=artwork || thumbnail==null || dirty!=0) return null;
        using var stream=await thumbnail.OpenReadAsync();
        if(stream.Size is < 8 or > 2097152) return null;
        using var reader=new DataReader(stream.GetInputStreamAt(0));
        var bytes=new byte[(int)stream.Size];
        if(await reader.LoadAsync((uint)bytes.Length)!=bytes.Length) return null;
        reader.ReadBytes(bytes);
        if(!Enabled || dirty!=0) return null;
        if(bytes is [137,80,78,71,13,10,26,10,..]) return (bytes,"image/png");
        if(bytes is [255,216,255,..]) return (bytes,"image/jpeg");
        return null;
    }

    public (string[] sources,string? source) ReadOutputs(bool share)
    {
        if(!share) {UnwatchOutputs();return ([],null);}
        try {WatchOutputs();} catch { /* Periodic snapshots remain available. */ }
        try {return Outputs.Read();} catch {UnwatchOutputs();return ([],null);}
    }

    public async Task<string> Read(bool shareOutputs=true)
    {
        Cleanup();
        var sessions=new List<string>{Auto};
        if(track!=null) sessions.Add(Local);
        var (sources,source)=ReadOutputs(shareOutputs);
        float? volume=null;
        bool? muted=null;
        try { (volume,muted)=Audio(); } catch { Unwatch(); }
        try
        {
            await SessionsReady();
            var choices=Sessions();
            sessions.AddRange(choices.Keys);
            if(pinned!=null)
            {
                selection=choices.FirstOrDefault(p=>p.Value==pinned).Key??Auto;
                if(selection==Auto) pinned=null;
            }
            var session=pinned??manager?.GetCurrentSession();
            var activeSession=choices.FirstOrDefault(p=>p.Value==session).Key;
            if (session!=current)
            {
                Detach();
                current=session;
                if (session!=null)
                {
                    session.MediaPropertiesChanged+=Changed;
                    session.PlaybackInfoChanged+=OnPlayback;
                }
            }
            if(SelectedTrack() is string local) return local;
            if (session!=null)
            {
                if (Interlocked.Exchange(ref dirty,0)!=0)
                {
                    title=artist=album="";
                    thumbnail=null;
                    artwork=null;
                    try {
                        var info=await session.TryGetMediaPropertiesAsync();
                        title=info.Title;
                        artist=info.Artist;
                        album=info.AlbumTitle;
                        thumbnail=info.Thumbnail;
                        if(thumbnail!=null) artwork=Guid.NewGuid().ToString("N");
                    } catch {dirty=1;}
                }
                var playback=session.GetPlaybackInfo();
                var controls=playback.Controls;
                string state=playback.PlaybackStatus switch {
                    GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing=>"playing",
                    GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused=>"paused",
                    _=>"idle"
                };
                double? duration=null,position=null;
                try {
                    var line=session.GetTimelineProperties();
                    var seconds=(line.EndTime-line.StartTime).TotalSeconds;
                    if(seconds is >0 and <31536000)
                    {
                        duration=seconds;
                        double elapsed=state=="playing" ? Math.Max(0,(DateTimeOffset.UtcNow-line.LastUpdatedTime).TotalSeconds)*(playback.PlaybackRate??1) : 0;
                        position=Math.Clamp((line.Position-line.StartTime).TotalSeconds+elapsed,0,seconds);
                    }
                } catch { /* Some live sessions do not expose a timeline. */ }
                string? repeat=playback.AutoRepeatMode switch {
                    MediaPlaybackAutoRepeatMode.Track=>"one", MediaPlaybackAutoRepeatMode.List=>"all",
                    MediaPlaybackAutoRepeatMode.None=>"off", _=>null
                };
                return JsonSerializer.Serialize(new {state,title,artist,album,sessions,selection,activeSession,volume,muted,sources,source,artwork,
                    duration,position,updated=DateTimeOffset.UtcNow,repeat,shuffle=playback.IsShuffleActive,
                    canShuffle=controls.IsShuffleEnabled,canRepeat=controls.IsRepeatEnabled,
                    seek=controls.IsPlaybackPositionEnabled && duration.HasValue,
                    playPause=selection==Auto || controls.IsPlayPauseToggleEnabled ||
                        (state=="playing" ? controls.IsPauseEnabled : controls.IsPlayEnabled),
                    play=controls.IsPlayEnabled,pause=controls.IsPauseEnabled,stop=controls.IsStopEnabled,
                    next=controls.IsNextEnabled || selection==Auto || manager?.GetCurrentSession()==session,
                    previous=controls.IsPreviousEnabled || selection==Auto || manager?.GetCurrentSession()==session});
            }
        }
        catch {Detach();}
        if(SelectedTrack() is string fallback) return fallback;
        string? SelectedTrack()
        {
            if(selection!=Local || track==null) return null;
            var status=track.Status();
            return JsonSerializer.Serialize(new {state=status.playing?"playing":"paused",title="Home Assistant audio",
                sessions,selection,sources,source,volume,muted,status.position,status.duration,updated=DateTimeOffset.UtcNow,
                play=true,pause=true,stop=true,seek=status.duration>0});
        }
        return JsonSerializer.Serialize(new {state="idle",playPause=selection==Auto,next=selection==Auto,previous=selection==Auto,sessions,selection,volume,muted,sources,source});
    }

    public async Task<bool> Command(string command,JsonElement value)
    {
        if (!Enabled) return false;
        if(command=="mode")
        {
            string? requested=value.GetString();
            if(requested is not ("Standard" or "Night" or "Speech focus")) return false;
            mode=requested;
            Mix();
            return true;
        }
        if(command=="source") return Outputs.Select(value.GetString());
        if(command is "volume" or "mute" or "up" or "down")
        {
            Audio(command,value);
            return true;
        }
        // The combined widget action is one key press, independent of cached state.
        // Never redirect a pinned or just-ended local track to another application.
        if(command=="play_pause")
        {
            if(selection==Auto) return SendMediaKey(0xb3); // VK_MEDIA_PLAY_PAUSE
            if(pinned is not Session target) return false;
            var info=target.GetPlaybackInfo();
            if(info.Controls.IsPlayPauseToggleEnabled) return await target.TryTogglePlayPauseAsync();
            return info.PlaybackStatus==GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
                ? await target.TryPauseAsync() : await target.TryPlayAsync();
        }
        Cleanup();
        if(command=="session") return Pick(value.GetString());
        if(selection==Local && track!=null)
        {
            if(command=="stop") trackId=ended=null;
            return track.Control(command,value);
        }
        if((pinned??manager?.GetCurrentSession()) is not Session session)
            return selection==Auto && (command is "next" or "previous") && SendSkipKey(command=="next");
        if(command=="seek")
        {
            var line=session.GetTimelineProperties();
            double seconds=value.GetDouble();
            if(!double.IsFinite(seconds) || seconds<0 || seconds>(line.EndTime-line.StartTime).TotalSeconds)
                throw new JsonException();
            return await session.TryChangePlaybackPositionAsync((line.StartTime+TimeSpan.FromSeconds(seconds)).Ticks);
        }
        return command switch {
            "play"=>await session.TryPlayAsync(),
            "pause"=>await session.TryPauseAsync(),
            "stop"=>await session.TryStopAsync(),
            "next"=>await Skip(session,true),
            "previous"=>await Skip(session,false),
            "shuffle"=>await session.TryChangeShuffleActiveAsync(value.GetBoolean()),
            "repeat"=>await session.TryChangeAutoRepeatModeAsync(value.GetString() switch {
                "off"=>MediaPlaybackAutoRepeatMode.None,"one"=>MediaPlaybackAutoRepeatMode.Track,
                "all"=>MediaPlaybackAutoRepeatMode.List,_=>throw new JsonException()}),
            _=>false
        };
    }

    void Detach()
    {
        if(current!=null)
        {
            current.MediaPropertiesChanged-=Changed;
            current.PlaybackInfoChanged-=OnPlayback;
        }
        current=null;
        title=artist=album="";
        thumbnail=null;
        artwork=null;
        dirty=1;
    }
}
