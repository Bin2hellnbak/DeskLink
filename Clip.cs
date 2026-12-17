using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;
using System.Text.Json;

namespace DeskLink;

// Audio is supplied by the paired HA host, never a command, file path or URI.
sealed class Clip : IDisposable
{
    public const int Limit=32*1024*1024;
    readonly InMemoryRandomAccessStream stream=new();
    readonly MediaPlayer player=new();
    readonly TaskCompletionSource opened=new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool Finished {get;private set;}
    MediaSource? source;
    public async Task Load(byte[] bytes, Action changed)
    {
        var type=bytes switch {
            [82,73,70,70,_,_,_,_,87,65,86,69,..]=>"audio/wav",
            [102,76,97,67,..]=>"audio/flac",
            [79,103,103,83,..]=>"audio/ogg",
            [73,68,51,..]=>"audio/mpeg",
            [255, var b,..] when (b&0xe0)==0xe0=>"audio/mpeg",
            _=>throw new InvalidDataException("Unsupported audio")
        };
        player.AutoPlay=false;
        player.CommandManager.IsEnabled=false;
        player.AudioCategory=MediaPlayerAudioCategory.Media;
#if TESTING
        player.IsMuted=true;
#endif
        player.MediaOpened+=(_,_)=>opened.TrySetResult();
        player.MediaFailed+=(_,_)=>{
            Finished=true;
            opened.TrySetException(new InvalidDataException("Windows could not decode the audio"));
            changed();
        };
        player.MediaEnded+=(_,_)=>{Finished=true;changed();};
        player.PlaybackSession.PlaybackStateChanged+=(_,_)=>changed();
        using(var writer=new DataWriter(stream))
        {
            writer.WriteBytes(bytes);
            await writer.StoreAsync();
            writer.DetachStream();
        }
        stream.Seek(0);
        source=MediaSource.CreateFromStream(stream,type);
        player.Source=source;
        await opened.Task.WaitAsync(TimeSpan.FromSeconds(6));
        if(!Media.Enabled) throw new OperationCanceledException();
    }

    public void Gain(double value) => player.Volume=value;
    public void Play() => player.Play();

    public (bool playing,double position,double duration) Status()
    {
        var p=player.PlaybackSession;
        return (p.PlaybackState==MediaPlaybackState.Playing,p.Position.TotalSeconds,p.NaturalDuration.TotalSeconds);
    }

    public bool Control(string command,JsonElement value)
    {
        switch(command)
        {
            case "pause": player.Pause();return true;
            case "play": player.Play();return true;
            case "stop": player.Pause();Finished=true;return true;
            case "seek":
                double seconds=value.GetDouble();
                if(!double.IsFinite(seconds) || seconds<0 || seconds>Status().duration) return false;
                player.PlaybackSession.Position=TimeSpan.FromSeconds(seconds);
                return true;
            default:return false;
        }
    }

    public void Dispose()
    {
        player.Dispose();
        source?.Dispose();
        stream.Dispose();
    }
}
