namespace DeskLink;

enum PowerAction { Shutdown, Restart, Sleep }

// Keep Windows out of the countdown. A nonzero shutdown.exe timeout implies /f.
sealed class ShutdownCountdown
{
    readonly object gate=new();
    readonly string file;
    readonly Action<PowerAction> executeAction;
    PowerAction action;
    bool viaPlayer;
    public PowerAction Action {get {lock(gate) return action;}}
    readonly TimeProvider clock;
    readonly Func<string,int,bool,PowerAction,bool> show;
    readonly Action<string> remove;
    string? pending;
    Func<bool>? authorized;
    ITimer? timer;
    bool preview,closed;
    int seconds=10;
    public const int Maximum=300;
    public int Seconds=>Volatile.Read(ref seconds);
    public bool Pending {get {lock(gate) return pending!=null;}}

    public ShutdownCountdown(string folder,Func<string,int,bool,PowerAction,bool> show,Action<string> remove,
        Action<PowerAction> shutdown,TimeProvider? clock=null)
    {
        file=Path.Combine(folder,"shutdown-delay.txt");
        this.show=show;
        this.remove=remove;
        executeAction=shutdown;
        this.clock=clock??TimeProvider.System;
        try {
            if(int.TryParse(File.ReadAllText(file),out int saved) && saved is >=1 and <=Maximum) seconds=saved;
        } catch { }
    }

    public void Save(int value)
    {
        if(value is <1 or >Maximum) throw new ArgumentOutOfRangeException(nameof(value));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file+".tmp",value.ToString());
        File.Move(file+".tmp",file,true);
        Volatile.Write(ref seconds,value);
    }

    public bool Request(Func<bool> allowed,bool test=false,PowerAction command=PowerAction.Shutdown,bool player=false)
    {
        lock(gate)
        {
            if(closed || !allowed()) return false;
            // A retried HTTP request must not reset the timer or turn a preview into a shutdown.
            if(pending!=null) return !preview && !test && action==command && viaPlayer==player;
            action=command;
            viaPlayer=player;
            int delay=Seconds;
            var id=Guid.NewGuid().ToString("N");
            pending=id;
            preview=test;
            authorized=allowed;
            try
            {
                if(show(id,delay,test,command) && allowed())
                {
                    timer=clock.CreateTimer(_=>Finish(id,true),null,TimeSpan.FromSeconds(delay),Timeout.InfiniteTimeSpan);
                    return true;
                }
            }
            catch { }
            Finish(id,false);
            return false;
        }
    }

    public void Respond(string argument)
    {
        if(argument.StartsWith("cancel=",StringComparison.Ordinal)) Finish(argument[7..],false);
        else if(argument.StartsWith("now=",StringComparison.Ordinal)) Finish(argument[4..],true);
    }

    void Finish(string id,bool proceed)
    {
        lock(gate)
        {
            if(pending!=id) return;
            pending=null;
            timer?.Dispose();
            timer=null;
            bool execute=proceed && !preview && !closed && authorized?.Invoke()==true;
            authorized=null;
            try {remove(id);} catch { }
            if(execute) executeAction(action);
        }
    }

    public void CancelRevoked()
    {
        lock(gate) {
            if(pending!=null && authorized?.Invoke()!=true) Finish(pending,false);
        }
    }

    public void Cancel(bool close=false)
    {
        lock(gate)
        {
            if(close) closed=true;
            if(pending!=null) Finish(pending,false);
        }
    }
}
