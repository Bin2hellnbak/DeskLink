using DeskLink;

static class ShutdownChecks
{
    static void Check(bool ok,[System.Runtime.CompilerServices.CallerLineNumber] int line=0)
    {
        if(!ok) throw new Exception($"Shutdown check failed at line {line}");
    }

    public static async Task Run()
    {
        string folder=Path.Combine(Path.GetTempPath(),"DeskLinkCountdown"+Guid.NewGuid().ToString("N"));
        int requests=0,shown=0,removed=0;
        bool available=true,permission=true;
        string token="";
        ShutdownCountdown Create()=>new(folder,(id,delay,preview,action)=>{
            token=id;
            shown=delay;
            return available;
        },_=>removed++,_=>Interlocked.Increment(ref requests));
        var c=Create();
        Check(c.Seconds==10 && c.Request(()=>true) && shown==10);
        c.Cancel();
        Check(removed==1 && !c.Pending);
        foreach(var bad in new[]{0,-1,301}) {
            try {c.Save(bad);throw new Exception("Unsafe delay");}
            catch(ArgumentOutOfRangeException) {}
        }
        c.Save(1);
        c=Create();
        Check(c.Seconds==1);
        available=false;
        Check(!c.Request(()=>true) && !c.Pending);
        available=true;
        Check(c.Request(()=>true,true) && shown==1 && !c.Request(()=>true));
        c.Respond("now="+token);
        Check(!c.Pending && requests==0);
        Check(c.Request(()=>permission));
        permission=false;
        c.Respond("now="+token);
        Check(!c.Pending && requests==0);
        Check(c.Request(()=>true));
        await Task.Delay(300);
        Check(c.Pending && requests==0);
        await Task.Delay(1100);
        Check(!c.Pending && requests==1);
        Check(c.Request(()=>true));
        c.Cancel(close:true);
        await Task.Delay(1100);
        Check(requests==1 && !c.Request(()=>true));
        Console.WriteLine("Shutdown delay, real timer, preview, blocked notifications, revocation and exit passed");
    }
}
