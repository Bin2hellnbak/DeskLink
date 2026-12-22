using DeskLink;
using System.Runtime.InteropServices;
using System.Text;

static class TrayMenuTests
{
    [DllImport("user32")] static extern int GetMenuItemCount(nint menu);
    [DllImport("user32")] static extern uint GetMenuState(nint menu,uint command,uint flags);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetMenuString(nint menu,uint command,StringBuilder text,int max,uint flags);

    static void Check(bool ok)
    {
        if(!ok) throw new Exception("Unexpected tray menu");
    }

    static string Label(TrayMenu menu,uint command)
    {
        var text=new StringBuilder(160);
        Check(GetMenuString(menu.Handle,command,text,text.Capacity,0)>0);
        return text.ToString();
    }

    // Explicit read-only probe. No profile edit, switch or menu invocation.
    public static void CheckSavedProfiles()
    {
        var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DeskLink");
        var sharing=System.Text.Json.JsonSerializer.Deserialize<Sharing>(File.ReadAllText(Path.Combine(folder,"sharing.json")))!;
        var profiles=new DisplayProfiles(folder,()=>{});
        Check(!profiles.Damaged);
        var state=sharing.Display ? profiles.Refresh() : null;
        using var menu=new TrayMenu(state,false);
        if(state is not {Options.Length:>0}){
            Check(GetMenuItemCount(menu.Handle)==2);
            Console.WriteLine("No tray profiles enabled");
            return;
        }
        Check(GetMenuItemCount(menu.Handle)==state.Options.Length+5);
        for(uint i=0;i<state.Options.Length;i++){
            string name=state.Options[i];
            Check(Label(menu,i+3)==name.Replace("&","&&"));
            bool active=(GetMenuState(menu.Handle,i+3,0)&8)!=0;
            Check(active==(state.Current==name));
            Check(menu.Selection(i+3)==(active || !state.Online ? null : name));
            Console.WriteLine($"{name}: {(active?"checked":state.Online?"selectable":"unavailable")}");
        }
    }

    public static void Run()
    {
        foreach(var state in new ProfileState?[]{null,new([],null,true)}){
            using var empty=new TrayMenu(state,false);
            Check(GetMenuItemCount(empty.Handle)==2 && Label(empty,1)=="Open app" && Label(empty,2)=="Exit");
            Check(empty.Selection(3)==null);
        }
        var saved=new ProfileState(["TV","Desk & TV","Büro"],"TV",true);
        using var menu=new TrayMenu(saved,false);
        Check(GetMenuItemCount(menu.Handle)==8);
        Check(Label(menu,3)=="TV" && Label(menu,4)=="Desk && TV" && Label(menu,5)=="Büro");
        Check((GetMenuState(menu.Handle,3,0)&8)!=0 && (GetMenuState(menu.Handle,4,0)&8)==0);
        Check(menu.Selection(4)=="Desk & TV" && menu.Selection(5)=="Büro");
        foreach(uint id in new uint[]{0,1,2,3,6,uint.MaxValue}) Check(menu.Selection(id)==null);
        using var busy=new TrayMenu(saved,true);
        using var offline=new TrayMenu(saved with {Online=false,Current=null},false);
        foreach(var m in new[]{busy,offline}) Check((GetMenuState(m.Handle,4,0)&1)!=0 && m.Selection(4)==null);
        using var changed=new TrayMenu(new(["Monitor"],null,true),false);
        Check(changed.Selection(3)=="Monitor" && (GetMenuState(changed.Handle,3,0)&8)==0);
        Console.WriteLine("Native tray menu labels, selection, current layout, disabled and empty states passed");
    }
}
