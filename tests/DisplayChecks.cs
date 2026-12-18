using DeskLink;
using System.Text.Json;

static class DisplayChecks
{
    static void Check(bool ok,[System.Runtime.CompilerServices.CallerLineNumber] int line=0)
    {
        if(!ok) throw new Exception($"Display check failed at line {line}");
    }
    sealed class Fake(Layout current) : IDisplays
    {
        public Layout Current=current;
        public bool Missing,Fail,FailRestore,Blank;
        public int Writes,Rescues,Settings;
        public bool IgnoreSettings;
        public void ApplySettings(Layout layout)
        {
            if(layout.Matches(Current)) return;
            Settings++;
            if(!IgnoreSettings && Settings>1) Current=layout;
        }
        public Layout Read()=>Current;
        public bool Visible()=>!Blank;
        public Action Validate(Layout layout)
        {
            if(!layout.Valid || Missing) throw new IOException();
            return ()=>{
                Writes++;
                if(Fail || FailRestore) {
                    Fail=false;
                    Blank=true;
                    throw new IOException();
                }
                Current=layout;
                Blank=false;
            };
        }
        public void Recover(){Rescues++;Blank=false;}
    }

    public static async Task Run()
    {
        var folder=Path.Combine(Path.GetTempPath(),"DeskLinkProfiles"+Guid.NewGuid().ToString("N"));
        var main=new ScreenMode("main",0,1920,1080,0,0,1,1,60,1,1,150,false);
        var other=main with {Monitor="second",Source=1,X=1920,ScalePercent=100,Hdr=true};
        var desk=new Layout([main,other]);
        var tv=new Layout([other with {X=0}]);
        Check(desk.Valid && tv.Valid && !new Layout([]).Valid && !new Layout([other]).Valid);
        Check(!new Layout([main,main]).Valid && desk.Matches(new([other,main])));
        Check(!desk.Matches(new([main,other with {Numerator=120}])));
        Check(!desk.Matches(new([main,other with {Rotation=2}])));
        Check(!desk.Matches(new([main with {ScalePercent=100},other])));
        Check(!desk.Matches(new([main,other with {Hdr=false}])));
        Check(!desk.Verified(new([main,other with {ScalePending=true}])));
        Check(!desk.Verified(new([main,other with {Hdr=null}])));
        Check(!desk.Matches(new([main,other with {X=-1920}])));
        Check(desk.Matches(new([main with {Numerator=60000,Denominator=1000},other])));
        Check(!desk.Matches(new([main with {Numerator=60000,Denominator=1001},other])));
        Check(WindowsDisplays.Percent(-2,0,2)==150 && WindowsDisplays.Percent(-2,-2,2)==100);
        Check(WindowsDisplays.Offset(-1,3,150)==1 && WindowsDisplays.Percent(-1,123456789,3)==null);
        Check(!WindowsDisplays.ValidScale(151));
        Check(WindowsDisplays.EffectivePercent(-4,-5,1)==100 && WindowsDisplays.Offset(-4,1,100)==-4);
        Check(WindowsDisplays.EffectivePercent(-4,123456789,1)==null);
        var legacy=JsonSerializer.Deserialize<Layout>("""{"Screens":[{"Monitor":"main","Source":0,"Width":1920,"Height":1080,"X":0,"Y":0,"Rotation":1,"Scaling":1,"Numerator":60,"Denominator":1,"Scan":1}]}""")!;
        Check(legacy.Valid && legacy.Matches(new([main])) && !new Layout([main]).Matches(legacy));
        var fake=new Fake(desk);
        int changes=0;
        DisplayProfiles Load()=>new(folder,()=>changes++,fake,()=>null);
        var profiles=Load();
        profiles.Edit(null,"Office");
        profiles.Edit("Office","Work desk");
        fake.Current=tv;
        profiles.Changed();
        Check(profiles.Refresh().Current==null);
        profiles.Edit(null,"TV");
        profiles=Load();
        Check(profiles.Refresh().Current=="TV" && profiles.State.Options.SequenceEqual(new[]{"Work desk","TV"}));
        try {profiles.Edit("TV","work DESK");throw new Exception("Accepted duplicate name");} catch(ArgumentException){}
        Check(!profiles.Switch("Unknown",()=>true) && !profiles.Switch("Work desk",()=>false));
        fake.Missing=true;
        Check(!profiles.Switch("Work desk",()=>true) && fake.Writes==0);
        fake.Missing=false;
        var broken=new DisplayProfiles(folder,()=>{},fake,()=>throw new IOException());
        Check(!broken.Switch("Work desk",()=>true) && fake.Writes==0);
        fake.Fail=true;
        Check(!profiles.Switch("Work desk",()=>true) && fake.Writes==2 && fake.Visible() && fake.Rescues==0);
        fake.FailRestore=true;
        Check(!profiles.Switch("Work desk",()=>true) && fake.Rescues==1 && fake.Visible());
        fake.FailRestore=false;
        int before=changes;
        using var cancel=new CancellationTokenSource();
        var listener=ProfileCommand.Listen(profiles,cancel.Token);
        Check(await ProfileCommand.Send("Work desk")==0);
        Check(profiles.Refresh().Current=="Work desk" && changes>before);
        Check(await ProfileCommand.Send("Unknown")==1);
        Check(await ProfileCommand.Send("")==2);
        cancel.Cancel();
        await listener;
        fake.Current=new([main with {ScalePercent=125},other with {Hdr=false}]);
        profiles.Changed();
        Check(profiles.Refresh().Current==null);
        profiles.Edit(null,"Alternate");
        int writes=fake.Writes;
        Check(profiles.Switch("Work desk",()=>true) && fake.Settings==2 && fake.Writes==writes);
        Check(desk.Matches(fake.Current));
        fake.IgnoreSettings=true;
        int limit=fake.Settings+2;
        Check(!profiles.Switch("Alternate",()=>fake.Settings<limit) && desk.Matches(fake.Current));
        fake.IgnoreSettings=false;
        fake.Current=new([main with {ScalePercent=175},other]);
        profiles.Edit("Alternate","Alternate",true);
        Check(Load().Refresh().Current=="Alternate");
        profiles.Edit("Alternate",null);
        profiles.Edit("TV",null);
        Check(Load().Refresh().Options.SequenceEqual(new[]{"Work desk"}));
        File.WriteAllText(Path.Combine(folder,"display-profiles.json"),"[] broken");
        var bad=Load();
        Check(bad.Damaged && !bad.Switch("TV",()=>true));
        Console.WriteLine("Display save, reload after restart, rename, delete, CLI, rollback and fallback passed");
    }
}
