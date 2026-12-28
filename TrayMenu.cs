using System.Runtime.InteropServices;

namespace DeskLink;

// Keep the exact names used to build this popup until it closes. Windows can
// dispatch other events while the user is choosing a command.
sealed class TrayMenu : IDisposable
{
    public const uint Open=1, Exit=2;
    const uint FirstProfile=3, Popup=0x10, Grayed=1, Checked=8;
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
        if(profiles is {Options.Length:>0} && AddProfiles(profiles,switching))
            this.profiles=switching ? null : profiles;
        AppendMenu(Handle,0,Exit,"Exit");
    }

    bool AddProfiles(ProfileState state,bool switching)
    {
        var submenu=CreatePopupMenu();
        if(submenu==0) return false;
        // Once attached, Windows destroys the submenu with its parent.
        if(!AppendMenu(Handle,Popup,(nuint)submenu,"Display profiles")){
            DestroyMenu(submenu);
            return false;
        }
        for(uint i=0;i<state.Options.Length;i++){
            var name=state.Options[i];
            uint flags=name==state.Current ? Checked : 0;
            if(switching || !state.Online) flags|=Grayed;
            AppendMenu(submenu,flags,FirstProfile+i,name.Replace("&","&&"));
        }
        return true;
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
