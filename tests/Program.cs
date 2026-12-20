using DeskLink;
using Microsoft.Win32;
using System.Text.Json;

void Check(bool ok) { if (!ok) throw new Exception("Check failed"); }
Check(Lighting.Path.StartsWith(@"Software\DeskLinkTest_"));
try {
    using var root=Registry.CurrentUser.CreateSubKey(Lighting.Path);
    using var device=root.CreateSubKey(@"Devices\Mock");
    foreach(var k in new[]{root,device})
        foreach(var name in new[]{"AmbientLightingEnabled","Brightness","Color","UseSystemAccentColor","EffectType"})
            k.SetValue(name,1);
    Lighting.Apply("""{"state":"ON","brightness":72,"color":{"r":23,"g":197,"b":250}}""");
    Check(Lighting.Read()==new Light(true,72,23,197,250,false,0));
    Check((int)device.GetValue("Color")! == unchecked((int)0xfffac517));
    Console.WriteLine(Lighting.Read());
    foreach(var bad in new[]{"{}", "[]", """{"state":"OFF","brightness":101}""", """{"color":{"r":-1}}""", """{"state":"toggle"}"""}) {
        bool rejected=false;
        try { Lighting.Apply(bad); } catch {rejected=true;}
        Check(rejected && Lighting.Read().Enabled);
    }
    Lighting.Apply("""{"state":"OFF"}""");
    Check(Lighting.Read()==new Light(false,72,23,197,250,false,0));
    Console.WriteLine("Passed");
} finally { Registry.CurrentUser.DeleteSubKeyTree(Lighting.Path,false); }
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
    Check(await ShutdownRequest(confirmShutdown)==401);
    Check(await ShutdownRequest(confirmShutdown,"commands/shutdown")==401);
    Check(api.ShutdownRequests==0);
    api.Custom.Save(null,"Local test","echo local_only_281",false);
    string commandId=api.Custom.Items.Single().Id;
    string customPath="commands/custom/"+commandId;
    Check((int)(await client.GetAsync("entities")).StatusCode==401);
    Check(await ShutdownRequest("""{"value":true}""","switches/demo_switch")==401);
    Check(await ShutdownRequest(confirmShutdown,customPath)==401);
    client.DefaultRequestHeaders.Authorization=new("Bearer",pair[1]);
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
    using var root=Registry.CurrentUser.CreateSubKey(Lighting.Path);
    foreach(var name in new[]{"AmbientLightingEnabled","Brightness","Color","UseSystemAccentColor","EffectType"})
        root.SetValue(name,0);
    using var body=new StringContent("""{"state":"ON","brightness":65}""",System.Text.Encoding.UTF8,"application/json");
    Check((int)(await client.PostAsync("light",body)).StatusCode==204);
    Check((int)(await client.PostAsync("media/unknown",null)).StatusCode==404);
    await client.GetStringAsync("state");
    await Task.Delay(200);
    using var doc=JsonDocument.Parse(await client.GetStringAsync("state"));
    var state=doc.RootElement;
    Check(state.GetProperty("light").GetProperty("level").GetInt32()==65);
    await api.EnableDynamic(false);
    using(var hidden=JsonDocument.Parse(await client.GetStringAsync("state")))
        Check(hidden.RootElement.GetProperty("light").ValueKind==JsonValueKind.Null);
    using(var blocked=new StringContent("""{"state":"OFF"}""",System.Text.Encoding.UTF8,"application/json"))
        Check((int)(await client.PostAsync("light",blocked)).StatusCode==404);
    Check(Lighting.Read().Enabled);
    await api.EnableDynamic(true);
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
    Check(await ShutdownRequest("""{"state":"ON"}""","light")==404);
    Check(await ShutdownRequest("""{"state":"ON"}""","aura")==404);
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
        var vendor=name=="icue"?api.Corsair:name=="aura"?api.Aura:api.Razer;
        await vendor.Enable(true);
        using var info=JsonDocument.Parse(await client.GetStringAsync("state"));
        Check(!info.RootElement.GetProperty(name).GetProperty("controlled").GetBoolean());
        Check(await InvalidRgb(name)==400);
        using var release=new StringContent("{\"release\":true}",System.Text.Encoding.UTF8,"application/json");
        Check((int)(await client.PostAsync(name,release)).StatusCode==204);
        await vendor.Enable(false);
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
    Registry.CurrentUser.DeleteSubKeyTree(Lighting.Path,false);
    try {await server;} catch(OperationCanceledException){}
}
var taskXml=System.Xml.Linq.XDocument.Parse(SignIn.Preview());
string? Field(string key)=>taskXml.Descendants().FirstOrDefault(x=>x.Name.LocalName==key)?.Value;
Check(Field("Command")==Environment.ProcessPath && Field("Arguments")=="--startup");
Check(Field("LogonTrigger")!=null && Field("Delay")==null);
Check(Field("RunLevel")!="HighestAvailable" && Field("Priority")=="5");
Check(Field("ExecutionTimeLimit")=="PT0S");
Console.WriteLine("Silent logon task XML and least privilege checks passed");

Check(AuraDriver.Hsl(0)==(0,0,0) && AuraDriver.Hsl(0xFFFFFF)==(0,0,1));
Check(AuraDriver.Hsl(0xFFFF00)==(0.5,1,0.5));
string[] kinds=["Mainboard_Master","VGA card","DRAM","AddressableStrip"];
var inventory="<root><devicelist>"+string.Concat(kinds.Select(k=>$"<device><type>{k}</type><model>test</model></device>"))+"</devicelist></root>";
var fixture="<root><header>AURA_3.0</header><app>AuraSync</app><viewport>"+
    string.Concat(kinds.Select((k,i)=>$"<group key='StaticSingleEff{i}'><device><type>{k}</type><model>test</model></device></group>"))+
    "</viewport><effectList>"+string.Concat(kinds.Select((_,i)=>$"<effect key='StaticSingleEff{i}'><initColor><hue>0</hue><saturation>0</saturation><lightness>0</lightness></initColor></effect>"))+
    "</effectList></root>";
var painted=AuraDriver.Paint(fixture,inventory,0xff00f2);
Check(painted.Applied==3);
Check(System.Xml.Linq.XElement.Parse(painted.Script).Descendants("hue").Select(h=>h.Value).SequenceEqual(["0.824837","0.824837","0","0"]));
Check(AuraDriver.Paint(fixture,inventory.Replace("VGA card","Disconnected"),0).Applied==1);
Console.WriteLine("ASUS static colour, board, GPU and excluded DRAM/strip checks passed");
using(var direct=new MemoryStream(new byte[]{0,0,0,3})) {
    await AuraDriver.SendDirect(direct,0xAABBCC,CancellationToken.None);
    Check(direct.ToArray().SequenceEqual(new byte[]{0xCC,0xBB,0xAA,3}));
}
foreach(byte partial in new byte[]{0,1,2}) {
    using var direct=new MemoryStream(new byte[]{0,0,0,partial});
    try {await AuraDriver.SendDirect(direct,0,CancellationToken.None);throw new Exception("Partial Aura reply accepted");}
    catch(IOException) {}
}
Console.WriteLine("Direct RGB byte order and both-device acknowledgement passed");
var colorQueue=AuraDriver.Queue<int>();
var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var ack=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var delivered=new List<int>();
var drain=AuraDriver.Drain(colorQueue.Reader,async color=>{
    delivered.Add(color);
    entered.TrySetResult();
    await ack.Task;
});
colorQueue.Writer.TryWrite(1);
await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
for(int i=2;i<=100;i++) colorQueue.Writer.TryWrite(i);
colorQueue.Writer.Complete();
ack.SetResult();
await drain.WaitAsync(TimeSpan.FromSeconds(1));
Check(delivered.SequenceEqual([1,100]));
Console.WriteLine("Aura burst coalescing and immediate reply handling passed");

var mock=new FakeRgb();
var rgb=new VendorLight(Path.Combine(Path.GetTempPath(),"DeskLinkRGB"+Guid.NewGuid().ToString("N")),mock,()=>{},fadeMs:0);
try {
    await rgb.Enable(true);
    const string solid="""{"state":"ON","brightness":50,"color":{"r":255,"g":0,"b":100}}""";
    Check(await rgb.Command(solid,()=>false)==403 && mock.Last==null);
    Check(await rgb.Command(solid,()=>true)==204 && mock.Last==0x320080);
    mock.Last=0;
    await rgb.Tick();
    Check(mock.Last==0); // Single-write drivers must stay idle.
    mock.RefreshSolid=true;
    await rgb.Tick();
    Check(mock.Last==0x320080);
    await rgb.Suspend(locked:true);
    await rgb.Tick();
    mock.Last=123;
    await rgb.Tick();
    Check(mock.Last==0);
    await rgb.Wake();
    Check(mock.Last==0x320080);
    Check(await rgb.Command("""{"state":"OFF"}""",()=>true)==204 && mock.Last==0);
    mock.Last=123;
    await rgb.Tick();
    Check(mock.Last==0);
    mock.RefreshSolid=false;
    Check(await rgb.Command("""{"state":"ON"}""",()=>true)==204 && mock.Last==0x320080);
    Check(await rgb.Command("""{"release":true}""",()=>true)==204 && mock.Last==null);
    mock.Fail=true;
    Check(await rgb.Command(solid,()=>true)==409 && rgb.State!.Controlled);
    mock.Fail=false;
    await rgb.Tick();
    Check(mock.Last==0x320080);
    await rgb.Close();
    await rgb.Resume();
    await rgb.Tick();
    Check(mock.Last==0x320080);
    mock.Fail=true;
    await rgb.Tick();
    Check(mock.Last==null && rgb.State!.Controlled);
    mock.Fail=false;
    await rgb.Tick();
    Check(mock.Last==0x320080);
} finally {await rgb.Enable(false);}
Check(Chroma.Validate("http://localhost:60655/chromasdk").Length>0);
foreach(var url in new[]{"http://localhost:1234/other","http://localhost:80/chromasdk","http://example.org:6555/chromasdk","http://localhost:1234/chromasdk?x"})
{
    try {Chroma.Validate(url);throw new Exception("Unexpected Chroma address accepted");}
    catch(IOException){}
}
Console.WriteLine("RGB opt-in, brightness, off, release, validation and failure checks passed");

var sdk=new ReconnectingRgb();
var lamp=new VendorLight(Path.Combine(Path.GetTempPath(),"DeskLinkRecovery"+Guid.NewGuid().ToString("N")),sdk,()=>{},fadeMs:0);
try {
    await lamp.Enable(true);
    Check(await lamp.Command("""{"state":"ON","brightness":50,"color":{"r":255,"g":0,"b":100}}""",()=>true)==204);
    sdk.Online=false;
    sdk.Last=null;
    await lamp.Tick();
    Check(lamp.State!.Enabled && lamp.State.Controlled && sdk.Listening && sdk.Writes==1);
    sdk.Online=true;
    await lamp.Tick();
    Check(sdk.Last==0x320080 && sdk.Writes==2);
    await lamp.Tick();
    Check(sdk.Writes==2);
    sdk.Revision++; // A fast restart between ticks, or a later device arrival.
    await lamp.Tick();
    Check(sdk.Writes==3 && sdk.Last==0x320080);
    sdk.Online=false;
    Check(await lamp.Command("""{"state":"OFF"}""",()=>true)==409);
    sdk.Online=true;
    await lamp.Tick();
    Check(sdk.Last==0 && !lamp.State.Enabled);
    sdk.Online=false;
    Check(await lamp.Command("""{"state":"ON","brightness":100}""",()=>true)==409);
    sdk.Online=true;
    await lamp.Tick();
    Check(sdk.Last==0x6400FF);
    Check(await lamp.Command("""{"release":true}""",()=>true)==204);
    sdk.Revision++;
    await lamp.Tick();
    Check(sdk.Last==null && !sdk.Listening);
    Check(await lamp.Command("""{"state":"ON"}""",()=>true)==204);
    await lamp.Enable(false);
    sdk.Revision++;
    await lamp.Tick();
    Check(sdk.Last==null && !sdk.Listening);
} finally {await lamp.Enable(false);}
Console.WriteLine("iCUE recovery, quick restart, device arrival, pending commands and release passed");

var bootFlag=Path.Combine(Path.GetTempPath(),"DeskLinkBoot"+Guid.NewGuid().ToString("N"));
var cold=new ReconnectingRgb();
VendorLight Restart()=>new(bootFlag,cold,()=>{},fadeMs:0);
var boot=Restart();
try {
    await boot.Enable(true);
    await boot.Resume();
    await boot.Tick();
    Check(!cold.Listening); // Legacy enabled flag, no override.
    Check(await boot.Command("""{"state":"ON","brightness":50,"color":{"r":255,"g":0,"b":100}}""",()=>true)==204);
    await boot.Close();
    cold.Online=false;
    var rgbReady=new TaskCompletionSource();
    boot=new(bootFlag,cold,()=>{},rgbReady.Task,fadeMs:0);
    await boot.Resume();
    await boot.Tick();
    Check(!cold.Listening && boot.State!.Controlled);
    rgbReady.SetResult();
    await boot.Tick();
    Check(cold.Listening && cold.Last==null && boot.State!.Controlled);
    await boot.Tick();
    cold.Online=true;
    cold.Revision++;
    await boot.Tick();
    Check(cold.Last==0x320080);
    await boot.Close();
    boot=new(bootFlag,cold,()=>{},new TaskCompletionSource().Task,fadeMs:0);
    await boot.Resume();
    await boot.Tick();
    Check(!cold.Listening);
    await boot.Command("""{"state":"ON","color":{"r":0,"g":255,"b":0}}""",()=>true);
    await boot.Tick();
    Check(cold.Last==0x008000);
    await boot.Command("""{"state":"OFF"}""",()=>true);
    await boot.Close();
    boot=Restart();
    await boot.Resume();
    await boot.Tick();
    Check(cold.Last==0 && !boot.State!.Enabled && boot.State.Level==50);
    await boot.Command("""{"state":"ON"}""",()=>true);
    Check(cold.Last==0x008000);
    await boot.Command("""{"release":true}""",()=>true);
    await boot.Close();
    boot=Restart();
    await boot.Resume();
    await boot.Tick();
    Check(!cold.Listening && !boot.State!.Controlled);
    File.WriteAllText(bootFlag,"broken JSON");
    await boot.Resume();
    await boot.Tick();
    Check(!cold.Listening);
    await boot.Command("""{"state":"ON"}""",()=>true);
    await boot.Enable(false);
    boot=Restart();
    await boot.Resume();
    await boot.Tick();
    Check(!cold.Listening && !boot.Enabled);
} finally {await boot.Enable(false);}
Console.WriteLine("Cold boot before iCUE, off, release, corrupt state and disabled recovery passed");

Check(Rainbow.Color(0,100)==255 && Rainbow.Color(512,100)==0xff00 && Rainbow.Color(1024,100)==0xff0000);
Check(Rainbow.Color(-1,50)==Rainbow.Color(1535,50) && Rainbow.Color(0,50)==128);
Check(Icue.StripOffsets([60,40,20,160,180,200]).SequenceEqual([1024,512,0,0,512,1024]));
for(int row=0;row<4;row++) {
    var report=O11Wave.Report(row,0,50);
    Check(report.Length==91 && report[8]==3 && report[11]==row && report[13]==15);
    if(row==0) Check(report[29]==128 && report[30]==0 && report[31]==0);
    Check(report.Skip(3).Take(87).Aggregate(0,(a,b)=>a^b)==0);
    Check(Enumerable.Range(0,16).Select(i=>BitConverter.ToString(report,14+i*3,3)).Distinct().Count()==11);
}
var paths=Enumerable.Range(0,4).SelectMany(r=>Enumerable.Range(0,16).Select(c=>O11Wave.Distance(r,c))).ToArray();
for(int pixel=0;pixel<44;pixel++) Check(paths.Count(v=>v==pixel)==(pixel<24 ? 1 : 2));
Check(O11Wave.Distance(0,5)==0 && O11Wave.Distance(3,0)==23);
Check(O11Wave.Distance(3,6)==24 && O11Wave.Distance(3,11)==24);
Check(O11Wave.Distance(0,10)==43 && O11Wave.Distance(0,15)==43);
Check(O11Wave.Report(4,0,100)[11]==8);
var caseAck=O11Wave.Report(3,0,0,0xFF0000);
Check(!O11Wave.Displaced(caseAck,0xFF3B00));
caseAck[1]=2;
Check(O11Wave.Displaced(caseAck,0xFF3B00));
Check(!O11Wave.Displaced(caseAck,0xFF0000));
caseAck[60]=42;
Check(O11Wave.Displaced(caseAck,0xFF0000));
caseAck[13]=255;
Check(!O11Wave.Displaced(caseAck,0xFF0000));
foreach(int solid in new[]{0,0xFF3300,0x0080FF}) {
    var packet=O11Wave.Solid(solid);
    Check(packet.Length==91 && packet[6]==9 && packet[7]==15 && packet[8]==2);
    Check(packet[9]==0 && packet[10]==0 && packet[11]==1 && packet[14]==1);
    Check(packet[15]==(byte)solid && packet[16]==(byte)(solid>>8) && packet[17]==(byte)(solid>>16));
    Check(packet.Skip(3).Take(87).Aggregate(0,(a,b)=>a^b)==0);
    packet[1]=2;
    Check(!O11Wave.Displaced(packet,solid) && O11Wave.Displaced(packet,solid^1));
    for(int row=0;row<4;row++) {
        var frame=O11Wave.Report(row,777,0,solid);
        for(int col=0;col<16;col++) {
            int index=14+col*3;
            Check((frame[index] | frame[index+1]<<8 | frame[index+2]<<16)==solid);
        }
    }
}
string cmdFolder=Path.Combine(Path.GetTempPath(),"DeskLinkCustom-"+Guid.NewGuid().ToString("N"));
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
await DeviceChecks.Run();
var keys=(int[][])Chroma.Grid("keyboard",0,100);
Check(keys.Length==6 && keys[0].Length==22 && keys[0].Distinct().Count()==22 && keys[0].SequenceEqual(keys[5]));
using(var frame=new MemoryStream(new byte[]{0,0,0,0,3})) {
    await AuraDriver.SendDirect(frame,AuraDriver.Pack(1024,80),CancellationToken.None,true);
    Check(frame.ToArray().SequenceEqual(new byte[]{0,4,80,1,3}));
}
var animDriver=new ReconnectingRgb();
int notifications=0;
var anim=new VendorLight(bootFlag+"-animation",animDriver,()=>notifications++,fadeMs:0);
try {
    await anim.Enable(true);
    await anim.Command("""{"state":"ON","effect":"cycle"}""",()=>true);
    int before=notifications;
    await Task.Delay(300);
    Check(animDriver.Writes>=3 && before==notifications);
    await anim.Command("""{"state":"OFF"}""",()=>true);
    await Task.Delay(120);
    Check(animDriver.Last==0);
    await anim.Command("""{"state":"ON","effect":"wave","brightness":35}""",()=>true);
    await anim.Close();
    await anim.Resume();
    await anim.Tick();
    Check(anim.State!.Effect=="wave" && anim.State.Level==35);
    await anim.Command("""{"state":"ON","color":{"r":255,"g":0,"b":0}}""",()=>true);
    await Task.Delay(120);
    Check(anim.State!.Effect=="solid" && animDriver.Last==89);
} finally {await anim.Enable(false);}
Console.WriteLine("Rainbow tick, brightness, grid, wave transport, persistence and solid restore passed");

Check(AuraDriver.BlendPacket(0x332211,1024,75).SequenceEqual(new byte[]{17,34,51,0,4,75}));
var half=new LightFrame(0xff,0).Blend(new(0,100),0.5);
Check(half==new LightFrame(128,50) && Rainbow.Overlay(half.Color,512,half.Wave)==0x8080);
Check(Rainbow.Overlay(half.Color,0,half.Wave)==255);
Check(new LightFrame(255,0).Blend(new(0xff0000,0),.5)==new LightFrame(0x800080,0));
var fadeDriver=new ReconnectingRgb();
var fadeLamp=new VendorLight(bootFlag+"-fade",fadeDriver,()=>{},fadeMs:400);
try {
    await fadeLamp.Enable(true);
    await fadeLamp.Command("""{"state":"ON","color":{"r":255,"g":0,"b":0}}""",()=>true);
    Check(fadeDriver.Last==0 && fadeLamp.State!.Color==255);
    await Task.Delay(180);
    Check(fadeDriver.Last is >0 and <255);
    int prior=fadeDriver.Last!.Value;
    await fadeLamp.Command("""{"state":"ON","color":{"r":0,"g":0,"b":255}}""",()=>true);
    Check(fadeDriver.Last>=prior && fadeDriver.Last<256);
    await Task.Delay(550);
    Check(fadeDriver.Last==0xff0000);
    int stable=fadeDriver.Writes;
    await Task.Delay(100);
    Check(fadeDriver.Writes==stable);
    await fadeLamp.Command("""{"state":"OFF"}""",()=>true);
    await Task.Delay(170);
    Check(fadeDriver.Last is >0 and <0xff0000);
    await Task.Delay(400);
    Check(fadeDriver.Last==0);
    await fadeLamp.Command("""{"state":"ON"}""",()=>true);
    await fadeLamp.Close();
    await fadeLamp.Resume();
    await fadeLamp.Tick();
    Check(fadeDriver.Last==0);
    await Task.Delay(550);
    Check(fadeDriver.Last==0xff0000);
    fadeDriver.Revision++;
    await fadeLamp.Tick();
    Check(fadeDriver.Last==0);
    await Task.Delay(550);
    Check(fadeDriver.Last==0xff0000);
    var saved=fadeLamp.State;
    await fadeLamp.Suspend();
    Check(fadeDriver.Last==0 && fadeLamp.State==saved);
    int writes=fadeDriver.Writes;
    await fadeLamp.Tick();
    Check(fadeDriver.Writes==writes);
    await fadeLamp.Command("""{"color":{"r":255,"g":0,"b":0}}""",()=>true);
    Check(fadeDriver.Last==0);
    await fadeLamp.PrepareWake();
    await fadeLamp.Wake();
    await Task.Delay(175);
    Check(fadeDriver.Last is >0 and <255);
    await fadeLamp.Wake();
    await Task.Delay(400);
    Check(fadeDriver.Last==255);
    await fadeLamp.Command("""{"state":"OFF"}""",()=>true);
    await fadeLamp.Suspend();
    await fadeLamp.PrepareWake();
    await fadeLamp.Wake();
    Check(fadeDriver.Last==0 && fadeLamp.State?.Enabled==false);
    Console.WriteLine("Suspend, wake, queued changes, duplicate resume and off state passed");
    Console.WriteLine($"Windows session lock flag: {WindowsSession.Locked()}");
    bool lockAtWake=false;
    var sessionLights=new SessionLighting(()=>lockAtWake,fadeLamp);
    await sessionLights.Change(session:true);
    await sessionLights.Change(session:false);
    Check(fadeDriver.Last==0);
    await fadeLamp.Command("""{"state":"ON"}""",()=>true);
    await Task.Delay(540);
    Check(fadeDriver.Last==255);
    var darkening=sessionLights.Change(request:true);
    await Task.Delay(180);
    Check(fadeDriver.Last is >0 and <255);
    await darkening;
    Check(fadeDriver.Last==0);
    await sessionLights.Change(session:true);
    await sessionLights.Change(request:false);
    await sessionLights.Change(session:true);
    await fadeLamp.Command("""{"color":{"r":0,"g":255,"b":0}}""",()=>true);
    fadeDriver.Revision++;
    await fadeLamp.Tick();
    Check(fadeDriver.Last==0 && fadeLamp.State?.Color==0xff00);
    await sessionLights.Change(sleep:true);
    await sessionLights.Change(sleep:false);
    await sessionLights.Change(sleep:false);
    await Task.Delay(500);
    Check(fadeDriver.Last==0);
    await sessionLights.Change(session:false);
    await Task.Delay(170);
    Check(fadeDriver.Last is >0 and <0xff00);
    await Task.Delay(400);
    Check(fadeDriver.Last==0xff00);
    await sessionLights.Change(sleep:true);
    lockAtWake=true;
    await sessionLights.Change(sleep:false);
    await Task.Delay(520);
    Check(fadeDriver.Last==0);
    await sessionLights.Change(session:false);
    await Task.Delay(550);
    Check(fadeDriver.Last==0xff00);
    await sessionLights.Change(sleep:true);
    lockAtWake=false;
    var waking=sessionLights.Change(sleep:false);
    await Task.Delay(120);
    await sessionLights.Change(session:true);
    await waking;
    await Task.Delay(510);
    Check(fadeDriver.Last==0);
    await fadeLamp.Command("""{"state":"OFF"}""",()=>true);
    await sessionLights.Change(session:false);
    Check(fadeDriver.Last==0);
    Console.WriteLine("Lock fade, locked reconnect, deferred colour, locked wake, late lock and unlock passed");
} finally {await fadeLamp.Enable(false);}
Console.WriteLine("Startup, reconnect, interruption, power, mixed wave and idle fade checks passed");

sealed class ReconnectingRgb : IReconnectableRgb
{
    public bool Listening {get;private set;}
    public bool Online {get;set;}=true;
    public int Revision {get;set;}
    public int Writes;
    public int? Last;
    public Task Set(int color){
        Listening=true;
        if(!Online) throw new IOException();
        Last=color;
        Writes++;
        return Task.CompletedTask;
    }
    public Task Release(){Last=null;Listening=false;return Task.CompletedTask;}
}

sealed class FakeRgb : IRgbDriver
{
    public int? Last;
    public bool RefreshSolid {get;set;}
    public bool Fail;
    public Task Check()=>Fail ? Task.FromException(new IOException()) : Task.CompletedTask;
    public Task Set(int color){if(Fail) throw new IOException(); Last=color;return Task.CompletedTask;}
    public Task Release(){Last=null;return Task.CompletedTask;}
}
