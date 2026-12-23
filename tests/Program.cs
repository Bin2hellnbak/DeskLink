using DeskLink;
using Microsoft.Win32;
using System.Text.Json;

void Check(bool ok) { if (!ok) throw new Exception("Check failed"); }
if(args.Contains("--check-updates")){
    var live=await Update.Check(CancellationToken.None);
    Console.WriteLine($"Verified release metadata for {live?.Version} ({live?.Size} bytes)");
    return;
}
using var workspace=TestWorkspace.Instance;
if(args.Contains("--check-tray")){
    TrayMenuTests.CheckSavedProfiles();
    return;
}
TrayMenuTests.Run();
if(args.Contains("--tray-tests")){
    await DisplayChecks.Run();
    return;
}
await UpdateTests.Run();
if(args.Contains("--update-tests")) return;

Check(SessionNames.Fallback(@"C:\Apps\music_player.exe")=="Music player");
Check(SessionNames.Fallback("Vendor.Sample_123!App")=="Sample");
Check(SessionNames.Fallback("308046B0AF4A39CB")=="Media player");
Check(SessionNames.Fallback("{d0b39541-e4b7-4f31-b904-2d1440d0477e}")=="Media player");
Check(SessionNames.Unique("Firefox",["firefox","Firefox (2)"])=="Firefox (3)");
Check(SessionNames.Unique("Automatic",[])=="Automatic (2)");
Check(SessionNames.Unique("DeskLink",[])=="DeskLink (2)");
Console.WriteLine("Firefox lookup: "+SessionNames.Resolve("308046B0AF4A39CB"));
Console.WriteLine("Windows music lookup: "+SessionNames.Resolve("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic"));
using(var media=new Media()){
    using var snapshot=JsonDocument.Parse(await media.Read());
    Console.WriteLine("Media session read: "+snapshot.RootElement.GetProperty("state").GetString());
    var names=snapshot.RootElement.GetProperty("sessions").EnumerateArray().Select(x=>x.GetString()).ToArray();
    Check(!names.Contains("308046B0AF4A39CB"));
    Console.WriteLine("Firefox present in live sources: "+names.Contains("Firefox"));
    var events=media.Notifications ?? throw new Exception("Audio endpoint listener was not registered");
    void Wake(Action notify) {
        long before=media.Revision;
        var waiting=media.Wait(before,CancellationToken.None);
        notify();
        Check(media.Revision>before);
        waiting.WaitAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
    }
    Wake(()=>events.OnDefaultDeviceChanged(NAudio.CoreAudioApi.DataFlow.Render,NAudio.CoreAudioApi.Role.Multimedia,"test"));
    Wake(()=>events.OnDeviceAdded("test"));
    Wake(()=>events.OnDeviceRemoved("test"));
    Wake(()=>events.OnDeviceStateChanged("test",NAudio.CoreAudioApi.DeviceState.Disabled));
    Wake(()=>events.OnPropertyValueChanged("test",default));
    using var reread=JsonDocument.Parse(await media.Read());
    Check(media.Notifications==events);
    media.Dispose();
    Check(media.Notifications==null);
    Console.WriteLine("Windows endpoint registration, simulated change callbacks and cleanup passed");
}


await DisplayChecks.Run();
var api=new Bridge();
bool dynamicShared=true;
bool? followAccent=null;
bool combined=false;
string? enabledVendor=null;
int forwarded=0,rgbLevel=0;
api.Sync.Stub=(target,payload)=>{
    forwarded++;
    if(target is "state" or "ready") {
        JsonElement? vendor=JsonSerializer.SerializeToElement(new {controlled=false});
        return new(200,new(enabledVendor=="icue"?vendor:null,enabledVendor=="chroma"?vendor:null,
            enabledVendor=="aura"?vendor:null,dynamicShared?JsonSerializer.SerializeToElement(new {level=rgbLevel}):null,dynamicShared,750,followAccent,combined));
    }
    if(target=="follow_accent" && followAccent.HasValue) {
        followAccent=JsonDocument.Parse(payload).RootElement.GetProperty("value").GetBoolean();
        return new(204);
    }
    if(target=="rgb" && combined) {
        using var command=JsonDocument.Parse(payload);
        followAccent=command.RootElement.GetProperty("effect").GetString()=="accent";
        return new(204);
    }
    if(target=="fade") {
        using var request=JsonDocument.Parse(payload);
        return new(request.RootElement.GetProperty("milliseconds").GetInt32()==750?204:400);
    }
    if(target=="light" && dynamicShared) {
        rgbLevel=JsonDocument.Parse(payload).RootElement.GetProperty("brightness").GetInt32();
        return new(204);
    }
    if(target==enabledVendor) return new(payload.Contains("release")?204:400);
    return new(404);
};
using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(70));
var ready=new TaskCompletionSource();
var server=Task.Run(()=>api.Run(s=>{Console.WriteLine(s);if(s.StartsWith("Discoverable")) ready.TrySetResult();},stop.Token));
try {
    await ready.Task.WaitAsync(TimeSpan.FromSeconds(16));
    using var browser=new Makaretu.Dns.ServiceDiscovery();
    var found=new TaskCompletionSource();
    browser.ServiceInstanceDiscovered+=(_,e)=>{
        if(e.ServiceInstanceName.ToString().StartsWith("DeskLink-"+api.PairingKey[..12],StringComparison.OrdinalIgnoreCase)) found.TrySetResult();
    };
    browser.QueryServiceInstances("_desklink._tcp");
    await found.Task.WaitAsync(TimeSpan.FromSeconds(6));
    Console.WriteLine("mDNS discovery passed");
    var pair=api.PairingKey.Split('.');
    var handler=new HttpClientHandler {UseProxy=false,ServerCertificateCustomValidationCallback=(_,cert,_,_)=>cert!.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256)==pair[0]};
    using var client=new HttpClient(handler){BaseAddress=new Uri("https://127.0.0.1:48527/v1/")};
    Check((int)(await client.GetAsync("state")).StatusCode==401);
    async Task<int> ShutdownRequest(string payload,string path="media/shutdown")
    {
        using var content=new StringContent(payload,System.Text.Encoding.UTF8,"application/json");
        using var result=await client.PostAsync(path,content);
        return (int)result.StatusCode;
    }
    const string confirmShutdown="""{"confirm":true}""";
    async Task<int> DisplayRequest(string payload) {
        using var command=new StringContent(payload,System.Text.Encoding.UTF8,"application/json");
        using var response=await client.PostAsync("display/profile",command);
        return (int)response.StatusCode;
    }
    Check(await DisplayRequest("""{"value":"Not saved"}""")==401);
    Check(await ShutdownRequest("""{"milliseconds":100}""","fade")==401);
    Check(await ShutdownRequest(confirmShutdown)==401);
    Check(await ShutdownRequest(confirmShutdown,"commands/shutdown")==401);
    Check(api.ShutdownRequests==0);
    api.Custom.Save(null,"Local test","echo local_only_281",false);
    string commandId=api.Custom.Items.Single().Id;
    string customPath="commands/custom/"+commandId;
    Check((int)(await client.GetAsync("entities")).StatusCode==401);
    Check(await ShutdownRequest("""{"value":true}""","switches/demo_switch")==401);
    Check(await ShutdownRequest("""{"value":true}""","switches/rgb_follow_accent")==401);
    Check(await ShutdownRequest(confirmShutdown,customPath)==401);
    Check(!api.Connected);
    client.DefaultRequestHeaders.Authorization=new("Bearer",pair[1]);
    const string accentKey="rgb_follow_accent",accentPath="switches/"+accentKey;
    async Task TestFollow()
    {
        combined=true;
        Check(await ShutdownRequest("""{"state":"ON","effect":"accent"}""","rgb")==204);
        using(var modern=JsonDocument.Parse(await client.GetStringAsync("state"))) {
            var info=modern.RootElement;
            Check(info.GetProperty("exposure").GetProperty("follow_effects").GetBoolean());
            Check(info.GetProperty("rgb_accent").GetBoolean());
            Check(!info.GetProperty("exposure").GetProperty("switches").GetProperty(accentKey).GetBoolean());
        }
        Check(await ShutdownRequest("""{"state":"ON","effect":"monitor"}""","rgb")==204 && followAccent==false);
        Check(await ShutdownRequest("""{"state":"ON","effect":"invalid"}""","rgb")==400);
        await api.Share(s=>s with {RgbAccent=false});
        Check(await ShutdownRequest("""{"state":"ON","effect":"monitor"}""","rgb")==404);
        Check(await ShutdownRequest("""{"state":"ON","effect":"accent"}""","rgb")==404);
        await api.Share(s=>s with {RgbAccent=true});
        combined=false;
        Console.WriteLine("Single RGB endpoint, follow effects, permissions and switch retirement passed");
    }
    if(args.Contains("--rgb-tests")) {await TestFollow();return;}
    if(args.Contains("--check-live-monitor")) {
        // Opt-in local test on a PC already following the accent, with no registry writes.
        api.Sync.Stub=null;
        var beforeRgb=(await api.Sync.Request("state")).State!;
        Check(beforeRgb.FollowEffects && beforeRgb.FollowAccent==true && !beforeRgb.DynamicEnabled);
        var originalLamps=new[]{beforeRgb.Icue,beforeRgb.Chroma,beforeRgb.Aura};
        Check(originalLamps.Any(x=>x!=null) && originalLamps.All(x=>x==null || x.Value.GetProperty("enabled").GetBoolean()));
        using var process=System.Diagnostics.Process.GetProcessesByName("SimpleSyncRGB")
            .First(p=>p.MainModule?.FileName==SimpleSyncClient.Exe);
        async Task Measure(string label) {
            process.Refresh();
            var cpu=process.TotalProcessorTime;
            var clock=System.Diagnostics.Stopwatch.StartNew();
            await Task.Delay(7000);
            process.Refresh();
            Console.WriteLine($"{label}: CPU {(process.TotalProcessorTime-cpu).TotalSeconds/clock.Elapsed.TotalSeconds/Environment.ProcessorCount:P3}, private {process.PrivateMemorySize64/1048576d:F1} MiB, working set {process.WorkingSet64/1048576d:F1} MiB");
        }
        await Measure("Accent");
        try {
            Check(await ShutdownRequest("""{"state":"ON","effect":"monitor"}""","rgb")==204);
            await Task.Delay(1800);
            await Measure("Monitor");
            using var liveState=JsonDocument.Parse(await client.GetStringAsync("state"));
            var root=liveState.RootElement;
            Check(!root.GetProperty("exposure").GetProperty("switches").GetProperty("rgb_follow_accent").GetBoolean());
            Check(root.GetProperty("exposure").GetProperty("follow_effects").GetBoolean());
            foreach(var key in new[]{"icue","chroma","aura"}) {
                var item=root.GetProperty(key);
                if(item.ValueKind!=JsonValueKind.Null) Check(item.GetProperty("effect").GetString()=="monitor");
            }
            Check((await api.Sync.Request("state")).State!.ScreenActive);
            Console.WriteLine("Live monitor sampling and combined lighting state verified");
        } finally {
            Check((await api.Sync.Request("rgb","""{"state":"ON","effect":"accent"}""")).Status==204);
            await Task.Delay(1800);
            var restored=(await api.Sync.Request("state")).State!;
            Check(restored.FollowAccent==true && !restored.ScreenActive && restored.FadeMs==beforeRgb.FadeMs);
            await Measure("Restored accent");
        }
        return;
    }
    if(args.Contains("--check-pairing")){
        await client.GetStringAsync("state");
        Check(SpinWait.SpinUntil(()=>api.Connected,1000));
        api.Revoke();
        Check(!api.Connected && (int)(await client.GetAsync("state")).StatusCode==401);
        Check(!api.Connected);
        Console.WriteLine("Authenticated pairing, connection status and revocation passed");
        return;
    }
    if(args.Contains("--check-live-accent")) {
        api.Sync.Stub=null;
        var original=(await api.Sync.Request("state")).State!;
        Check(!original.DynamicEnabled && original.FollowAccent==false);
        var lamps=new Dictionary<string,JsonElement?> {
            ["aura"]=original.Aura,["icue"]=original.Icue,["chroma"]=original.Chroma
        };
        Check(lamps.Values.All(x=>x==null || x.Value.GetProperty("controlled").GetBoolean()));
        var colour=new Windows.UI.ViewManagement.UISettings().GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent);
        try {
            Check(await ShutdownRequest("""{"value":true}""","switches/rgb_follow_accent")==204);
            await Task.Delay(2500);
            using var result=JsonDocument.Parse(await client.GetStringAsync("state"));
            Check(result.RootElement.GetProperty("switches").GetProperty("rgb_follow_accent").GetBoolean());
            foreach(var key in lamps.Keys.Where(k=>lamps[k]!=null)){
                var item=result.RootElement.GetProperty(key);
                Check(item.GetProperty("r").GetInt32()==colour.R && item.GetProperty("g").GetInt32()==colour.G &&
                      item.GetProperty("b").GetInt32()==colour.B);
            }
            Console.WriteLine($"Live HTTPS accent switch matched #{colour.R:X2}{colour.G:X2}{colour.B:X2}");
        } finally {
            var disabled=await api.Sync.Request("follow_accent","""{"value":false}""");
            var restore=await Task.WhenAll(lamps.Where(x=>x.Value!=null).Select(x=>{
                var lamp=x.Value!.Value;
                return api.Sync.Request(x.Key,JsonSerializer.Serialize(new {
                    state=lamp.GetProperty("enabled").GetBoolean()?"ON":"OFF",
                    brightness=lamp.GetProperty("level"),effect=lamp.GetProperty("effect"),
                    color=new {r=lamp.GetProperty("r"),g=lamp.GetProperty("g"),b=lamp.GetProperty("b")}
                }));
            }));
            Check(disabled.Status==204 && restore.All(x=>x.Status==204));
            await Task.Delay(1600);
            var restored=(await api.Sync.Request("state")).State!;
            Check(restored.FollowAccent==false && restored.Aura?.GetRawText()==original.Aura?.GetRawText() &&
                restored.Icue?.GetRawText()==original.Icue?.GetRawText() && restored.Chroma?.GetRawText()==original.Chroma?.GetRawText());
            Console.WriteLine("Original lighting restored, accent following disabled");
        }
        return;
    }
    if(args.Contains("--check-simple-sync")) {
        // Opt-in test against a running local app. Use temporary HTTPS credentials
        // and a no-op colour command so no real HA or pairing secrets are needed.
        api.Sync.Stub=null;
        using var live=JsonDocument.Parse(await client.GetStringAsync("state?rgb=pending"));
        var actual=live.RootElement;
        Check(actual.GetProperty("exposure").GetProperty("light").GetBoolean());
        foreach(var key in new[]{"icue","chroma","aura"}) {
            var value=actual.GetProperty(key);
            if(value.ValueKind==JsonValueKind.Null || !value.GetProperty("controlled").GetBoolean()) continue;
            var power=value.GetProperty("enabled").GetBoolean()?"ON":"OFF";
            Check(await ShutdownRequest(JsonSerializer.Serialize(new {state=power}),key)==204);
        }
        if(actual.GetProperty("fade_time").ValueKind==JsonValueKind.Number) {
            int original=actual.GetProperty("fade_time").GetInt32();
            try {
                foreach(int ms in new[]{0,1250,5000}) {
                    Check(await ShutdownRequest(JsonSerializer.Serialize(new {milliseconds=ms}),"fade")==204);
                    using var updated=JsonDocument.Parse(await client.GetStringAsync("state"));
                    Check(updated.RootElement.GetProperty("fade_time").GetInt32()==ms);
                }
                Check(await ShutdownRequest("""{"milliseconds":5001}""","fade")==400);
            } finally {
                Check(await ShutdownRequest(JsonSerializer.Serialize(new {milliseconds=original}),"fade")==204);
            }
            Console.WriteLine($"Live HTTPS fade values passed, restored {original} ms");
        }
        await api.Share(s=>s with {Rgb=false});
        using var disabled=JsonDocument.Parse(await client.GetStringAsync("state"));
        Check(!disabled.RootElement.GetProperty("exposure").GetProperty("light").GetBoolean());
        foreach(var key in new[]{"icue","chroma","aura","light"}) {
            Check(disabled.RootElement.GetProperty(key).ValueKind==JsonValueKind.Null);
            Check(await ShutdownRequest("""{"state":"OFF"}""",key)==404);
        }
        Check((await api.Sync.Request("ready")).State?.Any==true);
        Console.WriteLine("Live SimpleSyncRGB HTTPS read, vendor writes, sharing revocation and independence passed");
        return;
    }
    Check(await ShutdownRequest(confirmShutdown,customPath)==404);
    Check(!(await client.GetStringAsync("state")).Contains(commandId));
    api.Custom.Save(commandId,"Renamed","echo local_only_281",true);
    var customState=await client.GetStringAsync("state");
    Check(!customState.Contains("local_only_281"));
    using(var parsed=JsonDocument.Parse(customState))
        Check(parsed.RootElement.GetProperty("exposure").GetProperty("custom").GetProperty(commandId).GetString()=="Renamed");
    Check(await ShutdownRequest("""{"confirm":true,"line":"other"}""",customPath)==400);
    Check(await ShutdownRequest("""{"confirm":false}""",customPath)==400);
    Check(await ShutdownRequest(confirmShutdown,"commands/custom/"+Guid.NewGuid().ToString("N"))==404);
    Check(api.Custom.SimulatedLine==null);
    Check(await ShutdownRequest(confirmShutdown,customPath)==204);
    Check(api.Custom.SimulatedLine=="echo local_only_281");
    Check(await ShutdownRequest(confirmShutdown,customPath)==429);
    api.Custom.Save(commandId,"Renamed","echo local_only_281",false);
    Check(await ShutdownRequest(confirmShutdown,customPath)==404);
    api.Custom.Delete(commandId);
    Check(await ShutdownRequest(confirmShutdown,customPath)==404);
    Console.WriteLine("Authenticated custom command buttons, local-only lines, cooldown and revocation passed");
    using(var defaults=JsonDocument.Parse(await client.GetStringAsync("state"))) {
        Check(!defaults.RootElement.GetProperty("sensors").EnumerateObject().Any());
        Check(!defaults.RootElement.GetProperty("exposure").GetProperty("sensors").GetProperty("accent_color").GetBoolean());
    }
    var catalogBytes=await client.GetByteArrayAsync("entities");
    using(var catalogDoc=JsonDocument.Parse(catalogBytes))
    using(var legacyState=JsonDocument.Parse(await client.GetStringAsync("state"))) {
        var descriptors=catalogDoc.RootElement;
        Check(descriptors.GetProperty("switch").GetProperty("rgb_follow_accent").GetProperty("name").GetString()=="RGB Follow Windows accent colour");
        Check(descriptors.GetProperty("number").GetProperty("fade_time").GetProperty("name").GetString()=="RGB effect fade time");
        var tag=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(catalogBytes)).ToLowerInvariant();
        Check(legacyState.RootElement.GetProperty("catalog").GetString()==tag);
        Check(descriptors.GetProperty("version").GetInt32()==1);
        Check(descriptors.GetProperty("sensor").EnumerateObject().Count()==23);
        Check(descriptors.GetProperty("sensor").GetProperty("memory_available").GetProperty("unit").GetString()=="GiB");
        Check(descriptors.GetProperty("button").GetProperty("lock").GetProperty("name").GetString()=="Lock");
        Check(descriptors.GetProperty("switch").GetProperty("demo_switch").GetProperty("name").GetString()=="Demo switch");
        Check(!legacyState.RootElement.GetProperty("switches").EnumerateObject().Any());
        Check(!descriptors.GetRawText().Contains("local_only_281"));
    }
    Check(await ShutdownRequest(confirmShutdown,"actions/demo_action")==404);
    Check(await ShutdownRequest("""{"value":true}""","switches/demo_switch")==404);
    Check(HardwareReadings.Decode((100L<<16)|5250,101)==52.5);
    Check(HardwareReadings.Decode((100L<<16)|5250,109)==null);
    Check(HardwareReadings.Decode((100L<<16)|5250,99)==null);
    Check(HardwareReadings.Decode((100L<<16)|20000,100)==null);
    Check(HardwareReadings.Decode(0,0)==null);
    var enabledKeys=PcSensors.List.Select(x=>x.Key).ToArray();
    await api.Share(s=>s with {Sensors=enabledKeys});
    Check(await ShutdownRequest(confirmShutdown,"actions/unknown")==404);
    Check(await ShutdownRequest("""{"value":"yes"}""","switches/demo_switch")==400);
    Check(await ShutdownRequest("""{"value":true,"line":"extra"}""","switches/demo_switch")==400);
    Check(await ShutdownRequest("""{"value":true}""","switches/demo_switch")==204);
    using(var values=JsonDocument.Parse(await client.GetStringAsync("state")))
        Check(values.RootElement.GetProperty("switches").GetProperty("demo_switch").GetBoolean());
    Check(await ShutdownRequest("""{"confirm":false}""","actions/demo_action")==400);
    Check(await ShutdownRequest(confirmShutdown,"actions/demo_action")==204);
    using(var values=JsonDocument.Parse(await client.GetStringAsync("state")))
        Check(!values.RootElement.GetProperty("switches").GetProperty("demo_switch").GetBoolean());
    Console.WriteLine("Authenticated catalog, legacy state, dynamic buttons, typed switches and authorization passed");
    using(var metrics=JsonDocument.Parse(await client.GetStringAsync("state"))) {
        var values=metrics.RootElement.GetProperty("sensors");
        Check(values.EnumerateObject().Count()==20);
        var hardware=new[]{"cpu_temperature","gpu_temperature","gpu_usage"}.ToDictionary(k=>k,k=>values.GetProperty(k));
        foreach(var (key,value) in hardware) {
            Console.WriteLine($"{key} = {value.GetRawText()}");
            Check(value.ValueKind==JsonValueKind.Null || value.GetDouble()>=0 && value.GetDouble()<=(key=="gpu_usage"?100:150));
        }
        if(Environment.GetEnvironmentVariable("DESKLINK_DISCOVERY_FIXTURE") is string discoveryFile) {
            using var catalog=JsonDocument.Parse(await client.GetStringAsync("entities"));
            var sensor=hardware.Keys.ToDictionary(k=>k,k=>catalog.RootElement.GetProperty("sensor").GetProperty(k));
            File.WriteAllText(discoveryFile,JsonSerializer.Serialize(new {sensor,hardware}));
        }
        var accent=values.GetProperty("accent_color").GetString();
        Check(accent==PcSensors.Accent() && accent!.Length==7 && accent[0]=='#');
        Check(values.GetProperty("memory_available").GetDouble()>0 && values.GetProperty("memory_used").GetDouble()>0);
        Check(values.GetProperty("disk_usage").GetDouble() is >=0 and <=100);
        Check(values.GetProperty("display_count").GetInt32()>0);
        Console.WriteLine($"Windows accent {accent}, resolution {values.GetProperty("display_resolution")}, refresh {values.GetProperty("refresh_rate")} Hz");
    }
    await Task.Delay(1150);
    using(var extra=JsonDocument.Parse(await client.GetStringAsync("state"))) {
        foreach(var field in extra.RootElement.GetProperty("sensors").EnumerateObject())
            if(field.Value.ValueKind==JsonValueKind.Null) Console.WriteLine("No local reading: "+field.Name);
    }
    await api.Share(s=>s with {Sensors=["accent_color"]});
    using(var only=JsonDocument.Parse(await client.GetStringAsync("state"))) {
        Check(only.RootElement.GetProperty("sensors").EnumerateObject().Single().Name=="accent_color");
    }
    await api.Share(s=>s.WithSensor("accent_color",false));
    Console.WriteLine("Opt-in sensor values and independent revocation passed");
    Check(await DisplayRequest("""{"value":"Not saved"}""")==409);
    Check(await DisplayRequest("""{"screens":[]}""")==400);
    api.Profiles.Edit(null,"Temporary profile");
    using(var displayState=JsonDocument.Parse(await client.GetStringAsync("state")))
    {
        var profile=displayState.RootElement.GetProperty("displayProfile");
        Check(profile.GetProperty("current").GetString()=="Temporary profile");
        Check(!displayState.RootElement.GetProperty("displayProfile").GetRawText().Contains("Monitor"));
    }
    api.Profiles.Edit("Temporary profile",null);
    Console.WriteLine("Display API authentication, Windows validation and saved profile snapshot passed");
    using var body=new StringContent("""{"state":"ON","brightness":65}""",System.Text.Encoding.UTF8,"application/json");
    Check((int)(await client.PostAsync("light",body)).StatusCode==204);
    Check((int)(await client.PostAsync("media/unknown",null)).StatusCode==404);
    await client.GetStringAsync("state");
    await Task.Delay(200);
    using var doc=JsonDocument.Parse(await client.GetStringAsync("state"));
    var state=doc.RootElement;
    Check(state.GetProperty("light").GetProperty("level").GetInt32()==65);
    Check(!state.GetProperty("exposure").GetProperty("switches").GetProperty(accentKey).GetBoolean());
    followAccent=false;
    using(var supported=JsonDocument.Parse(await client.GetStringAsync("state"))) {
        Check(supported.RootElement.GetProperty("exposure").GetProperty("switches").GetProperty(accentKey).GetBoolean());
        Check(!supported.RootElement.GetProperty("switches").GetProperty(accentKey).GetBoolean());
    }
    Check(await ShutdownRequest("""{"value":1}""",accentPath)==400);
    Check(await ShutdownRequest("""{"value":true,"extra":0}""",accentPath)==400);
    Check(await ShutdownRequest("""{"value":true}""",accentPath)==204 && followAccent==true);
    await api.Share(s=>s with {RgbAccent=false});
    using(var revoked=JsonDocument.Parse(await client.GetStringAsync("state"))) {
        Check(!revoked.RootElement.GetProperty("switches").TryGetProperty(accentKey,out _));
        Check(!revoked.RootElement.GetProperty("exposure").GetProperty("switches").GetProperty(accentKey).GetBoolean());
    }
    Check(await ShutdownRequest("""{"value":false}""",accentPath)==404 && followAccent==true);
    await api.Share(s=>s with {RgbAccent=true});
    Check(await ShutdownRequest("""{"value":false}""",accentPath)==204 && followAccent==false);
    Console.WriteLine("Accent switch discovery, old clients, validation, command and revocation passed");
    await TestFollow();
    Check(state.GetProperty("fade_time").GetInt32()==750);
    Check(state.GetProperty("numbers").GetProperty("fade_time").GetDecimal()==0.75m);
    Check(await ShutdownRequest("""{"value":0.012}""","numbers/fade_time")==400);
    Check(await ShutdownRequest("""{"value":0.75}""","numbers/fade_time")==204);
    Check(state.GetProperty("exposure").GetProperty("numbers").GetProperty("fade_time").GetBoolean());
    await api.Share(s=>s with {RgbFade=false});
    using(var localOnly=JsonDocument.Parse(await client.GetStringAsync("state"))) {
        Check(localOnly.RootElement.GetProperty("fade_time").ValueKind==JsonValueKind.Null);
        Check(!localOnly.RootElement.GetProperty("exposure").GetProperty("numbers").GetProperty("fade_time").GetBoolean());
        Check(localOnly.RootElement.GetProperty("exposure").GetProperty("light").GetBoolean());
    }
    Check(await ShutdownRequest("""{"value":1}""","numbers/fade_time")==404);
    Check(await ShutdownRequest("""{"milliseconds":100}""","fade")==404);
    await api.Share(s=>s with {RgbFade=true});
    dynamicShared=false;
    using(var hidden=JsonDocument.Parse(await client.GetStringAsync("state")))
        Check(hidden.RootElement.GetProperty("light").ValueKind==JsonValueKind.Null);
    using(var blocked=new StringContent("""{"state":"OFF"}""",System.Text.Encoding.UTF8,"application/json"))
        Check((int)(await client.PostAsync("light",blocked)).StatusCode==404);
    dynamicShared=true;
    Check(state.GetProperty("memory").GetInt32()>0 && state.GetProperty("cpu").GetDouble()>=0);
    Media.Enabled=false;
    Check(await ShutdownRequest(confirmShutdown)==404);
    Check((int)(await client.PostAsync("media/up",null)).StatusCode==404);
    Check((int)(await client.GetAsync("media/artwork?id=test")).StatusCode==404);
    Check((int)(await client.PostAsync("media/source",null)).StatusCode==404);
    Check(await ShutdownRequest(confirmShutdown,"commands/shutdown")==204);
    Check(await ShutdownRequest(confirmShutdown,"commands/restart")==404);
    Check(await ShutdownRequest(confirmShutdown,"commands/sleep")==404);
    Check(await ShutdownRequest(confirmShutdown,"commands/unknown")==404);
    await api.Share(s=>s with {Restart=true,Sleep=true});
    Check(await ShutdownRequest(confirmShutdown,"commands/restart")==409);
    await api.Share(s=>s with {Shutdown=false});
    Check(!api.Countdown.Pending);
    Check(await ShutdownRequest(confirmShutdown,"commands/shutdown")==404);
    Check(await ShutdownRequest("{}","commands/restart")==400);
    Check(await ShutdownRequest(confirmShutdown,"commands/restart")==204);
    api.Countdown.Respond("now="+api.TestNotification);
    Check(api.LastCommand==PowerAction.Restart);
    Check(await ShutdownRequest(confirmShutdown,"commands/sleep")==204);
    api.Countdown.Respond("now="+api.TestNotification);
    Check(api.LastCommand==PowerAction.Sleep);
    Check(await ShutdownRequest(confirmShutdown,"commands/lock")==404);
    await api.Share(s=>s with {Lock=true});
    using(var locked=JsonDocument.Parse(await client.GetStringAsync("state")))
        Check(locked.RootElement.GetProperty("exposure").GetProperty("lock").GetBoolean());
    Check(await ShutdownRequest("{}","commands/lock")==400);
    Check(await ShutdownRequest(confirmShutdown,"commands/lock")==204);
    Check(api.LockRequests==1 && !api.Countdown.Pending);
    await api.Share(s=>s with {Lock=false});
    Check(await ShutdownRequest(confirmShutdown,"commands/lock")==404 && api.LockRequests==1);
    Console.WriteLine("Simulated immediate lock, opt-in and revocation passed");
    await api.Share(s=>s with {Cpu=false,Memory=false,Uptime=false,Rgb=false,Display=false});
    using(var restricted=JsonDocument.Parse(await client.GetStringAsync("state"))) {
        var data=restricted.RootElement;
        foreach(string key in new[]{"memory","cpu","uptime","media","light","aura","icue","chroma","displayProfile"})
            Check(data.GetProperty(key).ValueKind==JsonValueKind.Null);
        Check(data.GetProperty("audioOutput").GetProperty("sources").ValueKind==JsonValueKind.Array);
    }
    Check(await DisplayRequest("""{"value":"Not saved"}""")==404);
    int beforeDisabled=forwarded;
    Check(await ShutdownRequest("""{"state":"ON"}""","light")==404);
    Check(await ShutdownRequest("""{"state":"ON"}""","aura")==404);
    Check(await ShutdownRequest("""{"milliseconds":750}""","fade")==404);
    Check(forwarded==beforeDisabled);
    Media.Enabled=true;
    Check(await ShutdownRequest(confirmShutdown)==404);
    await api.Share(s=>s with {Output=false});
    Check(await ShutdownRequest("""{"value":"test"}""","audio/output")==404);
    Check(await ShutdownRequest("""{"value":"test"}""","media/source")==404);
    using(var limited=JsonDocument.Parse(await client.GetStringAsync("state"))) {
        var data=limited.RootElement;
        Check(!data.GetProperty("shutdown").GetBoolean() && data.GetProperty("exposure").GetProperty("media").GetBoolean());
        Check(data.GetProperty("media").GetProperty("sources").GetArrayLength()==0);
    }
    await api.Share(s=>new Sharing(Shutdown:true,Output:true));
    Console.WriteLine("Simulated standalone commands, revocation, conflicts, sensor, output, display and RGB permissions passed");
    Media.Enabled=true;
    Check((int)(await client.GetAsync("media/shutdown")).StatusCode==404);
    Check((int)(await client.PostAsync("media/shutdown",null)).StatusCode==415);
    Check(await ShutdownRequest("{}")==400);
    Check(await ShutdownRequest("""{"confirm":false}""")==400);
    Check(await ShutdownRequest("""{"confirm":true,"force":true}""")==400);
    Check(api.ShutdownRequests==0);
    Check(await ShutdownRequest(confirmShutdown)==204 && api.ShutdownRequests==0 && api.Countdown.Pending);
    var first=api.TestNotification;
    Check(first!=null && await ShutdownRequest(confirmShutdown)==204 && api.TestNotification==first);
    api.Countdown.Respond("cancel="+first);
    Check(!api.Countdown.Pending && api.ShutdownRequests==0);
    Check(await ShutdownRequest(confirmShutdown)==204);
    api.Countdown.Respond("now="+first);
    Check(api.Countdown.Pending && api.ShutdownRequests==0);
    var second=api.TestNotification;
    api.Countdown.Respond("now="+second);
    api.Countdown.Respond("now="+second);
    Check(!api.Countdown.Pending && api.ShutdownRequests==1);
    Check(await ShutdownRequest(confirmShutdown)==204);
    Media.Enabled=false;
    await api.MediaChanged();
    Check(!api.Countdown.Pending);
    Media.Enabled=true;
    await ShutdownChecks.Run();
    Console.WriteLine("Simulated shutdown: authorization, media toggle, validation and dispatch passed");
    async Task<int> SendValue(string action,object value) {
        using var content=new StringContent(JsonSerializer.Serialize(new {value}),System.Text.Encoding.UTF8,"application/json");
        using var response=await client.PostAsync("media/"+action,content);
        return (int)response.StatusCode;
    }
    Check(await SendValue("volume",1.5)==400);
    Check(await SendValue("volume",-1)==400);
    Check(await SendValue("mute","false")==400);
    using var now=JsonDocument.Parse(await client.GetStringAsync("state"));
    var player=now.RootElement.GetProperty("media");
    var labels=Outputs.Labels([("Speakers","two"),("Speakers","one"),("Headphones","three")]);
    Check(labels.Count==3 && labels["Speakers"]=="one" && labels["Speakers (2)"]=="two");
    Check(await SendValue("source","missing-"+Guid.NewGuid())==409);
    Check(await SendValue("source",false)==400);
    var selected=player.GetProperty("source").GetString();
    var sources=player.GetProperty("sources").EnumerateArray().Select(e=>e.GetString()).ToArray();
    Console.WriteLine($"Active playback devices: {sources.Length}");
    if(selected!=null)
    {
        Check(sources.Contains(selected));
        using var devices=new NAudio.CoreAudioApi.MMDeviceEnumerator();
        using var system=devices.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render,NAudio.CoreAudioApi.Role.Console);
        using var audio=devices.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render,NAudio.CoreAudioApi.Role.Multimedia);
        if(system.ID==audio.ID)
        {
            Check(await SendValue("source",selected)==204);
            using var refreshed=JsonDocument.Parse(await client.GetStringAsync("state"));
            Check(refreshed.RootElement.GetProperty("media").GetProperty("source").GetString()==selected);
            Console.WriteLine("Current output reselected and verified");
        }
    }
    if(player.GetProperty("volume").ValueKind==JsonValueKind.Number)
    {
        var level=player.GetProperty("volume").GetSingle();
        var mute=player.GetProperty("muted").GetBoolean();
        Check(level is >= 0 and <= 1);
        Check(await SendValue("volume",level)==204);
        Check(await SendValue("mute",mute)==204);
        using var updated=JsonDocument.Parse(await client.GetStringAsync("state"));
        var result=updated.RootElement.GetProperty("media");
        Check(Math.Abs(result.GetProperty("volume").GetSingle()-level)<.001 && result.GetProperty("muted").GetBoolean()==mute);
        Console.WriteLine("Windows volume and mute round trip passed");
    } else Console.WriteLine("No audio endpoint");
    if(player.TryGetProperty("artwork",out var art) && art.GetString()!=null) {
        var image=await client.GetAsync("media/artwork?id="+art.GetString());
        Console.WriteLine("Artwork: "+image.StatusCode);
    }
    Console.WriteLine("Media disabled and invalid payload checks passed");
    var sessions=player.GetProperty("sessions").EnumerateArray().Select(e=>e.GetString()).ToArray();
    Check(sessions.Contains("Automatic"));
    Check(player.GetProperty("playPause").GetBoolean());
    Check((int)(await client.PostAsync("media/play_pause",null)).StatusCode==204);
    Check(Media.TestKeyCodes.SequenceEqual(new byte[]{0xb3}));
    Media.TestKeyCodes.Clear();
    Check(await SendValue("session","invalid-session")==409);
    var wait=client.GetAsync("changes?since="+now.RootElement.GetProperty("revision").GetInt64());
    if(sessions.Length>1) Check(await SendValue("session",sessions[1]!)==204);
    Check(await SendValue("session","Automatic")==204);
    Check((int)(await wait.WaitAsync(TimeSpan.FromSeconds(3))).StatusCode==204);
    Console.WriteLine("Live change notification and session selection passed");

    async Task<int> AudioRequest(string route,byte[] data)
    {
        using var input=new ByteArrayContent(data);
        input.Headers.ContentType=new("application/octet-stream");
        using var response=await client.PostAsync("media/"+route,input);
        return (int)response.StatusCode;
    }
    Check(await AudioRequest("audio",new byte[32])==400);
    // Silent PCM WAV, also muted in the TESTING build.
    using var wave=new MemoryStream();
    using(var w=new BinaryWriter(wave,System.Text.Encoding.ASCII,true))
    {
        w.Write("RIFF"u8);w.Write(64036);w.Write("WAVEfmt "u8);w.Write(16);
        w.Write((short)1);w.Write((short)1);w.Write(16000);w.Write(32000);
        w.Write((short)2);w.Write((short)16);w.Write("data"u8);w.Write(64000);w.Write(new byte[64000]);
    }
    Check(await AudioRequest("audio",wave.ToArray())==204);
    using var trackState=JsonDocument.Parse(await client.GetStringAsync("state"));
    Check(trackState.RootElement.GetProperty("media").GetProperty("selection").GetString()=="DeskLink");
    Check((int)(await client.PostAsync("media/play_pause",null)).StatusCode==409);
    Check(Media.TestKeyCodes.Count==0);
    Check((int)(await client.PostAsync("media/pause",null)).StatusCode==204);
    Check(await AudioRequest("announce",wave.ToArray())==204);
    using var announcementState=JsonDocument.Parse(await client.GetStringAsync("state"));
    Check(announcementState.RootElement.GetProperty("media").GetProperty("selection").GetString()=="DeskLink");
    Check((int)(await client.PostAsync("media/stop",null)).StatusCode==204);
    Check(await SendValue("mode","Night")==204);
    Check(await SendValue("mode","other")==409);
    Check(Media.Gains("Night",false).music==.25);
    Check(Media.Gains("Speech focus",true).music<Media.Gains("Speech focus",false).music);
    Check(await SendValue("mode","Speech focus")==204);
    var ticket=Guid.NewGuid().ToString("N");
    async Task<int> Transport(object body)
    {
        using var input=new StringContent(JsonSerializer.Serialize(body),System.Text.Encoding.UTF8,"application/json");
        using var response=await client.PostAsync("media/transport",input);
        return (int)response.StatusCode;
    }
    Check(await AudioRequest("prepare?id="+ticket,wave.ToArray())==204);
    using var readyTrack=JsonDocument.Parse(await client.GetStringAsync("state"));
    Check(readyTrack.RootElement.GetProperty("playback").GetProperty("trackId").ValueKind==JsonValueKind.Null);
    Check(readyTrack.RootElement.GetProperty("playback").GetProperty("mode").GetString()=="Speech focus");
    Check(await Transport(new {id="wrong",action="start"})==409);
    Check(await Transport(new {id=ticket,action="start",at=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()+60000})==409);
    var timer=System.Diagnostics.Stopwatch.StartNew();
    Check(await Transport(new {id=ticket,action="start",at=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()+250})==204);
    Check(timer.ElapsedMilliseconds>=200);
    Check(await Transport(new {id=ticket,action="pause"})==204);
    Check(await Transport(new {id=ticket,action="seek",position=1.5})==204);
    Check(await Transport(new {id=ticket,action="play"})==204);
    await Task.Delay(1200);
    using var endedTrack=JsonDocument.Parse(await client.GetStringAsync("state"));
    Check(endedTrack.RootElement.GetProperty("playback").GetProperty("ended").GetString()==ticket);
    Check(await Transport(new {id=ticket,action="play"})==409);
    Check(await AudioRequest("prepare?id="+ticket,wave.ToArray())==204);
    Check(await Transport(new {id=ticket,action="cancel"})==204);
    Check(await Transport(new {id=ticket,action="start"})==409);
    Check(Media.SendSkipKey(true) && Media.SendSkipKey(false));
    Check(Media.TestKeyCodes.SequenceEqual(new byte[]{0xb0,0xb1}));
    Console.WriteLine("Timed playback, completion, cancellation, mixes and simulated media keys passed");
    Media.Enabled=false;
    await api.MediaChanged();
    Check((int)(await client.PostAsync("media/play_pause",null)).StatusCode==404);
    Check(Media.TestKeyCodes.Count==2);
    Check(await AudioRequest("audio",wave.ToArray())==404);
    Check(await AudioRequest("announce",wave.ToArray())==404);
    Console.WriteLine("Silent WAV, transport, announcement and sharing toggle passed");
    async Task<int> InvalidRgb(string path) {
        using var body=new StringContent("""{"brightness":101}""",System.Text.Encoding.UTF8,"application/json");
        using var response=await client.PostAsync(path,body);
        return (int)response.StatusCode;
    }
    foreach(string name in new[]{"icue","chroma","aura"})
    {
        Check(await InvalidRgb(name)==404);
        enabledVendor=name;
        using var info=JsonDocument.Parse(await client.GetStringAsync("state"));
        Check(!info.RootElement.GetProperty(name).GetProperty("controlled").GetBoolean());
        Check(await InvalidRgb(name)==400);
        using var release=new StringContent("{\"release\":true}",System.Text.Encoding.UTF8,"application/json");
        Check((int)(await client.PostAsync(name,release)).StatusCode==204);
        enabledVendor=null;
        Check(await InvalidRgb(name)==404);
    }
    Media.Enabled=true;
    Check(await ShutdownRequest(confirmShutdown)==204 && api.Countdown.Pending);
    api.Revoke();
    Check(!api.Countdown.Pending && api.ShutdownRequests==1);
    Media.Enabled=false;
    Check((int)(await client.GetAsync("state")).StatusCode==401);
    Console.WriteLine("HTTPS, pin, auth, control, metrics and revocation passed");
} finally {
    stop.Cancel();
    try {await server;} catch(OperationCanceledException){}
}
var taskXml=System.Xml.Linq.XDocument.Parse(SignIn.Preview());
string? Field(string key)=>taskXml.Descendants().FirstOrDefault(x=>x.Name.LocalName==key)?.Value;
Check(Field("Command")==Environment.ProcessPath && Field("Arguments")=="--startup");
Check(Field("LogonTrigger")!=null && Field("Delay")==null);
Check(Field("RunLevel")!="HighestAvailable" && Field("Priority")=="5");
Check(Field("ExecutionTimeLimit")=="PT0S");
Console.WriteLine("Silent logon task XML and least privilege checks passed");

string cmdFolder=workspace.Folder("Custom");
try {
    var commands=new CustomCommands(cmdFolder,()=>{});
    commands.Save(null,"Test button","exit /b 23",true);
    var savedCommand=commands.Items.Single();
    Check(commands.Validate("Test button","echo ok",null)!=null);
    Check(commands.Validate("New","a\nb",null)!=null);
    var restored=new CustomCommands(cmdFolder,()=>{});
    Check(restored.Items.Single()==savedCommand);
    string path=Path.Combine(cmdFolder,"custom-commands.bin");
    Check(!System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(path)).Contains(savedCommand.Line));
    Check(restored.Press(savedCommand.Id,()=>false)==403);
    using var shell=System.Diagnostics.Process.Start(CustomCommands.StartInfo(savedCommand.Line))!;
    await shell.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
    Check(shell.ExitCode==23);
    File.WriteAllBytes(path,[1,2,3]);
    var broken=new CustomCommands(cmdFolder,()=>{});
    Check(broken.Damaged && broken.Buttons.Count==0);
    Console.WriteLine("Encrypted commands, restart, damaged storage and harmless Windows shell launch passed");
} finally {
    File.Delete(Path.Combine(cmdFolder,"custom-commands.bin"));
    if(Directory.Exists(cmdFolder)) Directory.Delete(cmdFolder);
}
