using System.Runtime.InteropServices;

namespace DeskLink;

// The same identifier can represent a packaged app, a desktop shortcut (even
// a hash such as Firefox's), or a plain executable. Resolve it locally only.
static class SessionNames
{
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int SHParseDisplayName(string name,nint context,out nint item,uint flags,nint attributes);

    [DllImport("shell32.dll",ExactSpelling=true)]
    static extern int SHGetNameFromIDList(nint item,uint format,out nint name);

    static string? Registered(string id)
    {
        // Restrict parsing to a single child of AppsFolder. Never probe a file,
        // URL or network location supplied by a media session.
        if(id.Length is 0 or >256 || id is "." or ".." ||
            id.Any(c=>char.IsControl(c) || @"\/:*?""<>|".Contains(c))) return null;
        if(SHParseDisplayName(@"shell:AppsFolder\"+id,0,out var item,0,0)<0 || item==0) return null;
        try
        {
            if(SHGetNameFromIDList(item,0,out var name)<0 || name==0) return null;
            try {return Marshal.PtrToStringUni(name)?.Trim();}
            finally {Marshal.FreeCoTaskMem(name);}
        }
        finally {Marshal.FreeCoTaskMem(item);}
    }

    internal static string Resolve(string id)
    {
        string? label=null;
        try {label=Registered(id);}
        catch(COMException) {}
        if(string.IsNullOrWhiteSpace(label) || label==id) label=Fallback(id);
        return label.Length<=80 ? label : label[..80];
    }

    internal static string Fallback(string id)
    {
        string name=Path.GetFileName(id).Split('!')[0].Trim();
        if(name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)) name=name[..^4];
        if(name.Contains('_') && id.Contains('!')) name=name.Split('_')[0];
        if(Guid.TryParse(name,out _)) return "Media player";
        name=name.Split('.').Last().Replace('_',' ').Trim();
        if(name.Length>=16 && name.All(char.IsLetterOrDigit) && name.Any(char.IsDigit)) return "Media player";
        if(name.Length==0 || name.Any(char.IsControl) ||
           (name.Length>=8 && name.All(Uri.IsHexDigit)) || name.All(char.IsDigit))
            return "Media player";
        return name.ToLowerInvariant() switch {
            "msedge" => "Microsoft Edge",
            "chrome" => "Google Chrome",
            "vlc" => "VLC media player",
            "wmplayer" => "Windows Media Player",
            "zunemusic" => "Media Player",
            _ => char.ToUpperInvariant(name[0])+name[1..]
        };
    }

    internal static string Unique(string label,IEnumerable<string> taken)
    {
        bool Used(string candidate)=>candidate.Equals("Automatic",StringComparison.OrdinalIgnoreCase)
            || candidate.Equals("DeskLink",StringComparison.OrdinalIgnoreCase)
            || taken.Contains(candidate,StringComparer.OrdinalIgnoreCase);
        string name=label;
        for(int n=2;Used(name);n++) name=$"{label} ({n})";
        return name;
    }
}
