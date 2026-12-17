using System.IO.Pipes;
using System.Security.Principal;
using System.Text;

namespace DeskLink;

static class ProfileCommand
{
    static readonly UTF8Encoding Utf8=new(false,true);
    static readonly string Pipe=$"DeskLink.Profiles.{System.Diagnostics.Process.GetCurrentProcess().SessionId}.{WindowsIdentity.GetCurrent().User}";
#if TESTING
    static readonly string Name=Pipe+".test."+Environment.ProcessId;
#else
    static readonly string Name=Pipe;
#endif
    public static bool Handle(string[] args)
    {
        if(args.Length<2 || !args[1].Equals("--display-profile",StringComparison.OrdinalIgnoreCase)) return false;
        Environment.ExitCode=args.Length==3 ? Send(args[2]).GetAwaiter().GetResult() : 2;
        return true;
    }

    internal static async Task<int> Send(string name)
    {
        try {
            if(name.Length is <1 or >64 || name.Any(char.IsControl)) return 2;
            using var client=new NamedPipeClientStream(".",Name,PipeDirection.InOut,
                PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly,TokenImpersonationLevel.Identification);
            await client.ConnectAsync(1200).ConfigureAwait(false);
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var data=Utf8.GetBytes(name);
            await client.WriteAsync(new byte[]{(byte)data.Length},timeout.Token).ConfigureAwait(false);
            await client.WriteAsync(data,timeout.Token).ConfigureAwait(false);
            var response=new byte[1];
            await client.ReadExactlyAsync(response,timeout.Token).ConfigureAwait(false);
            return response[0];
        }
        catch {return 3;}
    }

    public static async Task Listen(DisplayProfiles profiles,CancellationToken stop)
    {
        while(!stop.IsCancellationRequested)
        {
            try {
                using var server=new NamedPipeServerStream(Name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly,256,256);
                await server.WaitForConnectionAsync(stop).ConfigureAwait(false);
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(stop);
                deadline.CancelAfter(2000);
                var length=new byte[1];
                await server.ReadExactlyAsync(length,deadline.Token).ConfigureAwait(false);
                if(length[0] is 0 or >192) continue;
                var bytes=new byte[length[0]];
                await server.ReadExactlyAsync(bytes,deadline.Token).ConfigureAwait(false);
                string name=Utf8.GetString(bytes);
                if(name.Length>64 || name.Any(char.IsControl)) continue;
                bool ok=profiles.Switch(name,()=>!stop.IsCancellationRequested);
                await server.WriteAsync(new byte[]{ok?(byte)0:(byte)1},stop).ConfigureAwait(false);
            }
            catch(OperationCanceledException) when(stop.IsCancellationRequested){return;}
            catch {
                if(!stop.IsCancellationRequested) await Task.Delay(250).ConfigureAwait(false);
            }
        }
    }
}
