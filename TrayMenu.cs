using System.Runtime.InteropServices;

namespace DeskLink;

// Keep the exact names used to build this popup until it closes. Windows can
// dispatch other events while the user is choosing a command.
sealed class TrayMenu : IDisposable
{
    public const uint Open=1, Exit=2;
    const uint FirstProfile=3, Separator=0x800, Grayed=1, Checked=8;
    [DllImport("user32")] static extern nint CreatePopupMenu();
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern bool AppendMenu(nint menu,uint flags,nuint command,string text);
    [DllImport("user32")] static extern bool DestroyMenu(nint menu);

    public nint Handle {get;private set;}
    readonly ProfileState? profiles;

    public TrayMenu(ProfileState? profiles,bool switching)
    {
        Handle=CreatePopupMenu();
        if(Handle==0) return;
        AppendMenu(Handle,0,Open,"Open app");
        if(profiles is {Options.Length:>0}){
            this.profiles=switching ? null : profiles;
            AppendMenu(Handle,Separator,0,"");
            AppendMenu(Handle,Grayed,0,switching ? "Switching display…" : "Display profiles");
            for(uint i=0;i<profiles.Options.Length;i++){
                var name=profiles.Options[i];
                uint flags=name==profiles.Current ? Checked : 0;
                if(switching || !profiles.Online) flags|=Grayed;
                AppendMenu(Handle,flags,FirstProfile+i,name.Replace("&","&&"));
            }
            AppendMenu(Handle,Separator,0,"");
        }
        AppendMenu(Handle,0,Exit,"Exit");
    }

    public string? Selection(uint command)
    {
        if(profiles is not {Online:true} || command<FirstProfile) return null;
        uint index=command-FirstProfile;
        if(index>=profiles.Options.Length) return null;
        var name=profiles.Options[index];
        return name==profiles.Current ? null : name;
    }

    public void Dispose()
    {
        if(Handle!=0) DestroyMenu(Handle);
        Handle=0;
    }
}
