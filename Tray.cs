using System.Runtime.InteropServices;
namespace DeskLink;

sealed class Tray : IDisposable
{
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct IconData
    {
        public int size;
        public nint handle;
        public uint id,flags,callback;
        public nint icon;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)] public string tip;
    }
    delegate nint Proc(nint h,uint m,nint w,nint l,nuint id,nuint data);
    [DllImport("comctl32")] static extern bool SetWindowSubclass(nint h,Proc proc,nuint id,nuint data);
    [DllImport("comctl32")] static extern nint DefSubclassProc(nint h,uint m,nint w,nint l);
    [DllImport("shell32",CharSet=CharSet.Unicode)] static extern bool Shell_NotifyIcon(uint command,ref IconData data);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern uint RegisterWindowMessage(string name);
    [DllImport("user32")] static extern bool PostMessage(nint h,uint m,nint w,nint l);
    [DllImport("user32")] public static extern uint GetDpiForWindow(nint h);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern nint LoadImage(nint instance,string path,uint type,int cx,int cy,uint flags);
    [DllImport("user32")] static extern bool DestroyIcon(nint icon);
    static readonly uint restore=RegisterWindowMessage("DeskLink.Show.369114");
    static readonly uint restart=RegisterWindowMessage("TaskbarCreated");
    public static void Wake()=>PostMessage(0xffff,restore,0,0);
    readonly Proc proc;
    IconData info;
    public Tray(nint hwnd,Action show)
    {
        int size=(int)(GetDpiForWindow(hwnd)/6);
        info=new(){size=Marshal.SizeOf<IconData>(),handle=hwnd,id=1,flags=7,callback=0x8051,
            icon=LoadImage(0,Path.Combine(AppContext.BaseDirectory,"DeskLink.ico"),1,size,size,0x10),tip="DeskLink"};
        proc=(h,m,w,l,id,data)=>{
            if (m==restart) Shell_NotifyIcon(0,ref info);
            if (m==restore || (m==info.callback && (l==0x202 || l==0x205 || l==0x400))) show();
            return DefSubclassProc(h,m,w,l);
        };
        if (!SetWindowSubclass(hwnd,proc,1,0)) throw new InvalidOperationException("Tray initialization failed");
        Shell_NotifyIcon(0,ref info);
    }
    public void Dispose(){ Shell_NotifyIcon(2,ref info); DestroyIcon(info.icon); }
}
