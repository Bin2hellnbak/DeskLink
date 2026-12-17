using System.Runtime.InteropServices;
using System.Text.Json;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;

namespace DeskLink;

sealed partial class Media
{
    string mode="Standard";
    string? trackId,ended,preparedId;
    Clip? prepared;
    long expires;

    public object Playback => new {mode,trackId,ended};

    // These gains affect only DeskLink audio, never Windows master volume.
    internal static (double music,double speech) Gains(string mode,bool speaking)=>mode switch
    {
        "Night" => (.25,.35),
        "Speech focus" => (speaking ? .12 : 1,1),
        _ => (1,1)
    };

    void Mix()
    {
        var gains=Gains(mode,announcement!=null);
        track?.Gain(gains.music);
        announcement?.Gain(gains.speech);
    }

    void DiscardPrepared()
    {
        prepared?.Dispose();
        prepared=null;
        preparedId=null;
    }

    public async Task Prepare(byte[] bytes,string id)
    {
        if(!Guid.TryParseExact(id,"N",out _)) throw new JsonException();
        DiscardPrepared();
        var next=new Clip();
        try {await next.Load(bytes,Signal);}
        catch {next.Dispose();throw;}
        prepared=next;
        preparedId=id;
        expires=Environment.TickCount64+60000;
    }

    public async Task<bool> Transport(JsonElement data)
    {
        Cleanup();
        var id=data.GetProperty("id").GetString();
        var action=data.GetProperty("action").GetString();
        if(!Enabled || string.IsNullOrEmpty(id)) return false;
        if(action=="cancel")
        {
            if(preparedId==id) DiscardPrepared();
            return true;
        }
        bool start=action=="start";
        var candidate=start ? prepared : track;
        if(candidate==null || id!=(start ? preparedId : trackId)) return false;
        if(data.TryGetProperty("at",out var time))
        {
            long delay=time.GetInt64()-DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if(delay>1500 || delay< -1000) return false;
            if(delay>0) await Task.Delay((int)delay);
        }
        if(!Enabled) return false;
        if(start)
        {
            if(data.TryGetProperty("position",out var pos) && !candidate.Control("seek",pos)) return false;
            track?.Dispose();
            track=prepared;
            trackId=preparedId;
            prepared=null;
            preparedId=null;
            selection=Local;
            pinned=null;
            ended=null;
            Mix();
            if(!data.TryGetProperty("paused",out var paused) || !paused.GetBoolean()) candidate.Play();
        }
        else
        {
            data.TryGetProperty("position",out var position);
            if(action is not ("play" or "pause" or "stop" or "seek") || !candidate.Control(action,position)) return false;
            if(action=="stop"){trackId=null;ended=null;Cleanup();}
        }
        Signal();
        return true;
    }

    [DllImport("user32.dll")]
    static extern void keybd_event(byte key,byte scan,uint flags,nuint extra);

    async Task<bool> Skip(Session session,bool forward)
    {
        var controls=session.GetPlaybackInfo().Controls;
        if(forward ? controls.IsNextEnabled : controls.IsPreviousEnabled)
        {
            if(forward ? await session.TrySkipNextAsync() : await session.TrySkipPreviousAsync()) return true;
        }
        // A keyboard media key targets Windows' current session. Never send it for
        // a pinned player when Windows would route it to another session.
        if(!Enabled || (pinned!=null && manager?.GetCurrentSession()!=session)) return false;
        return SendSkipKey(forward);
    }

#if TESTING
    internal static readonly List<byte> TestKeyCodes=new();
#endif
    internal static bool SendSkipKey(bool forward)
        => SendMediaKey(forward ? (byte)0xb0 : (byte)0xb1);

    static bool SendMediaKey(byte key)
    {
        if(!Enabled) return false;
#if TESTING
        TestKeyCodes.Add(key);
#else
        keybd_event(key,0,1,0);
        keybd_event(key,0,3,0);
#endif
        return true;
    }
}
