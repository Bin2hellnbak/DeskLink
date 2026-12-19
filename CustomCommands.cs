using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;

namespace DeskLink;

sealed record CustomCommand(string Id,string Name,string Line,bool Enabled);

sealed class CustomCommands
{
    public const int NameLimit=64,LineLimit=4096;
    readonly string file;
    readonly Action signal;
    readonly object gate=new();
    volatile CustomCommand[] items=[];
    readonly Dictionary<string,long> lastRun=new();
    public IReadOnlyList<CustomCommand> Items=>items;
    public bool Damaged {get;}
    // This projection is the only command data available to the API.
    public Dictionary<string,string> Buttons=>items.Where(c=>c.Enabled).ToDictionary(c=>c.Id,c=>c.Name);

    public CustomCommands(string folder,Action changed)
    {
        file=Path.Combine(folder,"custom-commands.bin");
        signal=changed;
        try {
            if(!File.Exists(file)) return;
            if(new FileInfo(file).Length>4*1024*1024) throw new InvalidDataException();
            var bytes=ProtectedData.Unprotect(File.ReadAllBytes(file),null,DataProtectionScope.CurrentUser);
            var saved=JsonSerializer.Deserialize<CustomCommand[]>(bytes)??throw new InvalidDataException();
            if(saved.Length>128 || saved.Any(c=>!Guid.TryParseExact(c.Id,"N",out _) ||
                Problem(c.Name,c.Line,saved,c.Id)!=null) || saved.DistinctBy(c=>c.Id).Count()!=saved.Length)
                throw new InvalidDataException();
            items=saved;
        } catch {Damaged=true;}
    }

    static string? Problem(string name,string line,IEnumerable<CustomCommand> list,string? id)
    {
        if(string.IsNullOrWhiteSpace(name) || name.Length>NameLimit || name.Any(char.IsControl))
            return "Enter a button name.";
        if(new[]{"Shutdown","Restart","Sleep","Lock"}.Contains(name,StringComparer.OrdinalIgnoreCase) ||
            list.Any(c=>c.Id!=id && string.Equals(c.Name,name,StringComparison.OrdinalIgnoreCase)))
            return "Choose a different name. This one is already in use.";
        if(string.IsNullOrWhiteSpace(line) || line.Length>LineLimit || line.Any(char.IsControl))
            return "Enter a single Windows command line.";
        return null;
    }

    public string? Validate(string name,string line,string? id)=>Problem(name.Trim(),line.Trim(),items,id);

    public void Save(string? id,string name,string line,bool enabled)
    {
        name=name.Trim();
        line=line.Trim();
        lock(gate) {
            if(Validate(name,line,id) is string problem) throw new ArgumentException(problem);
            var next=items.ToList();
            var command=new CustomCommand(id??Guid.NewGuid().ToString("N"),name,line,enabled);
            if(id==null) {
                if(next.Count>=128) throw new ArgumentException("The list already has 128 commands.");
                next.Add(command);
            } else {
                int i=next.FindIndex(c=>c.Id==id);
                if(i<0) throw new InvalidOperationException();
                next[i]=command;
            }
            Commit(next.ToArray());
        }
    }

    public void Delete(string id)
    {
        lock(gate) {
            Commit(items.Where(c=>c.Id!=id).ToArray());
            lastRun.Remove(id);
        }
    }

    void Commit(CustomCommand[] next)
    {
        if(Damaged) throw new InvalidDataException();
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        byte[] data=ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(next),null,DataProtectionScope.CurrentUser);
        File.WriteAllBytes(file+".tmp",data);
        File.Move(file+".tmp",file,true);
        items=next;
        signal();
    }

    // No part of the HTTP request is interpolated into the process invocation.
    internal static ProcessStartInfo StartInfo(string line)=>new(Path.Combine(Environment.SystemDirectory,"cmd.exe")) {
        Arguments="/d /s /c \""+line+"\"",
        WorkingDirectory=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        CreateNoWindow=true,UseShellExecute=false
    };

#if TESTING
    public string? SimulatedLine;
#endif
    public int Press(string id,Func<bool> authorized)
    {
        lock(gate) {
            if(!authorized()) return 403;
            var saved=items.FirstOrDefault(c=>c.Id==id && c.Enabled);
            if(saved==null) return 404;
            long now=Environment.TickCount64;
            if(lastRun.TryGetValue(id,out long last) && now-last<1000) return 429;
#if TESTING
            SimulatedLine=saved.Line;
#else
            try {
                using var identity=WindowsIdentity.GetCurrent();
                if(new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return 403;
                using var process=Process.Start(StartInfo(saved.Line));
                if(process==null) return 503;
            } catch {return 503;}
#endif
            lastRun[id]=now;
            return 204;
        }
    }
}
