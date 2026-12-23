using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;

namespace DeskLink;

// Only the existing PC RGB data contract crosses the process boundary.
sealed class SimpleSyncClient
{
    internal sealed record Snapshot(JsonElement? Icue,JsonElement? Chroma,JsonElement? Aura,JsonElement? Light,bool DynamicEnabled,int? FadeMs=null,bool? FollowAccent=null,bool FollowEffects=false,bool ScreenActive=false)
    {
        public bool Any=>DynamicEnabled || Icue!=null || Chroma!=null || Aura!=null;
    }
    internal sealed record Reply(int Status,Snapshot? State=null);
    static readonly JsonSerializerOptions Web=new(JsonSerializerDefaults.Web){MaxDepth=6};
    static readonly string Name="SimpleSyncRGB.v1."+WindowsSession.Id;
    public static readonly string Exe=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs","SimpleSyncRGB","SimpleSyncRGB.exe");
    public static bool Installed=>File.Exists(Exe);
    public static bool Running {
        get {
            if(!Mutex.TryOpenExisting(@"Local\SimpleSyncRGB.Lighting",out var mutex)) return false;
            mutex.Dispose();
            return true;
        }
    }
    EventWaitHandle? sharing;
    public void Sharing(bool enabled)
    {
        if(!enabled) {sharing?.Dispose();sharing=null;return;}
        try {sharing??=new EventWaitHandle(false,EventResetMode.ManualReset,@"Local\SimpleSyncRGB.Bridge.v1");}
        catch(UnauthorizedAccessException) {}
    }
    public static void Open()
    {
        if(!Installed) throw new FileNotFoundException();
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Exe) {
            UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(Exe)!});
    }

    internal static async Task Watch(Action signal,CancellationToken stop)
    {
        try {
            using var ev=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\SimpleSyncRGB.Changed.v1");
            var wait=ThreadPool.RegisterWaitForSingleObject(ev,(_,_)=>{
                if(!stop.IsCancellationRequested) signal();
            },null,Timeout.Infinite,false);
            try { await Task.Delay(Timeout.Infinite,stop); }
            finally {wait.Unregister(null);}
        } catch(OperationCanceledException) {} catch(UnauthorizedAccessException) {}
    }
#if TESTING
    public Func<string,string,Reply>? Stub;
#endif
    public async Task<Reply> Request(string target,string body="",bool mirror=false,Func<bool>? allowed=null,CancellationToken stop=default)
    {
        if(allowed?.Invoke()==false) return new(403);
#if TESTING
        if(Stub!=null) return Stub(target,body);
#endif
        try {
            if(!Running) return new(503);
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(target=="prepareLock"?620:target is "state" or "ready"?900:4800);
            using var pipe=new NamedPipeClientStream(".",Name,PipeDirection.InOut,
                PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly,TokenImpersonationLevel.Identification);
            await pipe.ConnectAsync(500,timeout.Token);
            pipe.ReadMode=PipeTransmissionMode.Message;
            if(allowed?.Invoke()==false) return new(403);
            var data=JsonSerializer.SerializeToUtf8Bytes(new {target,body,mirror},Web);
            if(data.Length>8192) return new(400);
            await pipe.WriteAsync(data,timeout.Token);
            byte[] buffer=new byte[8192];
            int count=await pipe.ReadAsync(buffer,timeout.Token);
            if(!pipe.IsMessageComplete) return new(503);
            var reply=JsonSerializer.Deserialize<Reply>(buffer.AsSpan(0,count),Web);
            return reply is {Status:200 or 204 or 400 or 403 or 404 or 409 or 503}?reply:new(503);
        } catch(Exception e) when(e is IOException or TimeoutException or UnauthorizedAccessException or
            OperationCanceledException or JsonException or InvalidOperationException) {return new(503);}
    }
}
