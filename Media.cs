using Windows.Media.Control;
using System.Text.Json;
using Manager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;

namespace DeskLink;

sealed class Media : IDisposable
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
    void Changed(Session sender, MediaPropertiesChangedEventArgs args) => Interlocked.Exchange(ref dirty,1);

    public async Task<string> Read()
    {
        manager ??= await Manager.RequestAsync();
        var session=manager.GetCurrentSession();
        if (session!=current)
        {
            Dispose();
            current=session;
            if (session!=null) session.MediaPropertiesChanged+=Changed;
            dirty=1;
            title=artist=album="";
        }
        if (session==null) return """{"state":"idle"}""";
        if (Interlocked.Exchange(ref dirty,0)!=0)
        {
            try {
                var info=await session.TryGetMediaPropertiesAsync();
                title=info.Title;
                artist=info.Artist;
                album=info.AlbumTitle;
            } catch {dirty=1; title=artist=album="";}
        }
        var playback=session.GetPlaybackInfo();
        var controls=playback.Controls;
        string state=playback.PlaybackStatus switch {
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing=>"playing",
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused=>"paused",
            _=>"idle"
        };
        return JsonSerializer.Serialize(new {state,title,artist,album,
            play=controls.IsPlayEnabled,pause=controls.IsPauseEnabled,
            next=controls.IsNextEnabled,previous=controls.IsPreviousEnabled});
    }

    public async Task<bool> Command(string command)
    {
        if (!Enabled || manager?.GetCurrentSession() is not Session session) return false;
        return command switch {
            "play"=>await session.TryPlayAsync(),
            "pause"=>await session.TryPauseAsync(),
            "next"=>await session.TrySkipNextAsync(),
            "previous"=>await session.TrySkipPreviousAsync(),
            _=>false
        };
    }

    public void Dispose()
    {
        if (current!=null) current.MediaPropertiesChanged-=Changed;
        current=null;
    }
}
