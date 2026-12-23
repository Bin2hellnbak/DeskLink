using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace DeskLink;

public partial class App : Application
{
    readonly Mutex instance = new(false,@"Local\DeskLink.Lighting");
    Window window = null!;
    Tray tray = null!;
    readonly Bridge bridge=new();
    CancellationTokenSource? cancel;
    Task running = Task.CompletedTask;
    string discovery="Starting local discovery…";
    TextBlock status = new(){ TextWrapping=TextWrapping.Wrap, MaxLines=3 };
    readonly DispatcherTimer timer = new(){Interval=TimeSpan.FromSeconds(2)};

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        if (ProfileCommand.Handle(Environment.GetCommandLineArgs())) { Exit(); return; }
        if (DisplayGuard.Handle(Environment.GetCommandLineArgs())) { Exit(); return; }
        if (SignIn.HandleHelper(Environment.GetCommandLineArgs())) { Exit(); return; }
        if (!instance.WaitOne(0)) { if (!Environment.GetCommandLineArgs().Contains("--startup")) Tray.Wake(); Exit(); return; }
        window = new Window {Title="DeskLink", SystemBackdrop=new MicaBackdrop()};
        window.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory,"DeskLink.ico"));
        window.AppWindow.Closing += (_,e) => { if(!quitting) { e.Cancel=true; Hide(); } };
        tray = new Tray(WindowNative.GetWindowHandle(window),RequestShow,()=>window.DispatcherQueue.TryEnqueue(Quit),bridge.DevicesChanged,_=>{},bridge.SessionChanged,
            ()=>new TrayMenu(bridge.Shared.Display ? bridge.Profiles.Refresh() : null,switchingProfile),
            name=>window.DispatcherQueue.TryEnqueue(()=>SwitchTrayProfile(name)));
        bridge.Notice.Register(bridge.Countdown);
        cancel=new();
        var queue=window.DispatcherQueue;
        running=Task.WhenAll(
            Task.Run(()=>bridge.Run(s=>queue.TryEnqueue(()=>discovery=s),cancel.Token)),
            Task.Run(()=>ProfileCommand.Listen(bridge.Profiles,cancel.Token)));
        timer.Tick += async (_,_)=>{
            if(bridge.Profiles.State.Options.Length!=0) await Task.Run(bridge.Profiles.Refresh);
            Refresh();
        };
        if (!Environment.GetCommandLineArgs().Contains("--startup")) RequestShow();
        if(Update.Installed) _=WatchUpdates(cancel.Token);
    }

    Update? availableUpdate;
    TextBlock? updateText;
    Button? updateButton;
    bool updating;
    string updateStatus="";

    void ShowUpdateStatus(string message)
    {
        updateStatus=message;
        if(updateText!=null) updateText.Text=message;
        if(updateButton!=null){
            updateButton.IsEnabled=!updating;
            updateButton.Content=availableUpdate==null?"Check for updates":"Install update";
        }
    }

    async Task WatchUpdates(CancellationToken token)
    {
        try {
            await Task.Delay(TimeSpan.FromSeconds(30),token);
            await Task.Run(Update.Clean,token);
            while(!token.IsCancellationRequested){
                if(Update.Automatic && !updating) await CheckUpdates(token);
                await Task.Delay(TimeSpan.FromHours(24),token);
            }
        } catch(OperationCanceledException) {}
    }

    async Task CheckUpdates(CancellationToken token)
    {
        updating=true;
        ShowUpdateStatus("Checking GitHub…");
        try {
            availableUpdate=await Update.Check(token);
            updateStatus=availableUpdate is {} next?$"DeskLink {next.Version} is available.":"You're up to date.";
        } catch {updateStatus="Couldn’t check for updates. Try again later.";}
        finally {updating=false;if(!quitting) ShowUpdateStatus(updateStatus);}
    }

    async void UpdateClick(object sender,RoutedEventArgs args)
    {
        if(updating || quitting) return;
        if(availableUpdate is not {} next){await CheckUpdates(cancel!.Token);return;}
        updating=true;
        ShowUpdateStatus(updateStatus);
        try {
            var prompt=new ContentDialog {XamlRoot=window.Content.XamlRoot,
                Title=$"Install DeskLink {next.Version}?",
                Content=$"Download the {next.Size/1048576.0:F1} MB installer and any changed components? DeskLink will briefly disconnect from Home Assistant and restart in the tray. Your settings will stay in place.",
                PrimaryButtonText="Install and restart",CloseButtonText="Not now",DefaultButton=ContentDialogButton.Close};
            if(await prompt.ShowAsync()!=ContentDialogResult.Primary || quitting) return;
            ShowUpdateStatus("Downloading and verifying the installer…");
            await next.Install(()=>!quitting && !bridge.Countdown.Pending,cancel!.Token);
        } catch {updateStatus=bridge.Countdown.Pending?"Wait for the power countdown to finish.":"Update couldn’t finish. Try again later.";}
        finally {updating=false;if(!quitting) ShowUpdateStatus(updateStatus);}
    }

    bool quitting;
    async void Quit()
    {
        if(quitting) return;
        quitting=true;
        bridge.Countdown.Cancel(close:true);
        bridge.Notice.Close();
        timer.Stop();
        tray.Dispose();
        cancel?.Cancel();
        await Task.WhenAny(running,Task.Delay(1500));
        Exit();
    }

    // WinUI initialization can pump another tray click before Content is set.
    // Queue once and hold the guard through construction and activation.
    bool opening;
    void RequestShow()
    {
        if(quitting || opening) return;
        opening=true;
        try {
            if(!window.DispatcherQueue.TryEnqueue(()=>{
                try {if(!quitting) Show();}
                catch(Exception ex) {ReportOpenFailure(ex);}
                finally {opening=false;}
            })) opening=false;
        }
        catch(Exception ex) {opening=false;ReportOpenFailure(ex);}
    }

    static void ReportOpenFailure(Exception ex)
    {
        try {
            var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DeskLink");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder,"window-error.log"),$"{DateTimeOffset.Now:u} {ex.GetType().Name} 0x{ex.HResult:X8} {ex.StackTrace}");
        } catch { }
    }

    void Show()
    {
        if (window.Content==null)
        {
            window.Content=Panel();
            double scale=Tray.GetDpiForWindow(WindowNative.GetWindowHandle(window))/96.0;
            window.AppWindow.Resize(new SizeInt32((int)(620*scale),(int)(794*scale)));
        }
        Refresh();
        timer.Start();
        window.AppWindow.Show();
        window.Activate();
    }

    void Hide() { timer.Stop(); window.AppWindow.Hide(); }

    void Refresh()
    {
        refreshProfiles?.Invoke();
        refreshShutdown?.Invoke();
        foreach(var update in sections) update();
    }

    Action? refreshShutdown;
    readonly List<Action> sections=new();

    static TextBlock Hint(string text)=>new() {Text=text,FontSize=13,Opacity=.75,TextWrapping=TextWrapping.Wrap};

    static Grid Line(UIElement labels,FrameworkElement control)
    {
        var grid=new Grid {ColumnSpacing=14,Padding=new Thickness(4,6,4,6)};
        grid.ColumnDefinitions.Add(new());
        grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        grid.Children.Add(labels);
        Grid.SetColumn(control,1);
        control.VerticalAlignment=VerticalAlignment.Center;
        grid.Children.Add(control);
        return grid;
    }

    static StackPanel Labels(string name,string? detail=null)
    {
        var labels=new StackPanel {VerticalAlignment=VerticalAlignment.Center,Spacing=2};
        labels.Children.Add(new TextBlock {Text=name,FontSize=15,TextWrapping=TextWrapping.Wrap});
        if(detail!=null) labels.Children.Add(Hint(detail));
        return labels;
    }

    Expander Section(string name,string glyph,StackPanel panel,Func<string> description)
    {
        var header=new StackPanel {Orientation=Orientation.Horizontal,Spacing=16,Margin=new Thickness(2,5,0,5)};
        header.Children.Add(new FontIcon {Glyph=glyph,FontSize=20,VerticalAlignment=VerticalAlignment.Center});
        var labels=Labels(name);
        var hint=Hint(description());
        labels.Children.Add(hint);
        header.Children.Add(labels);
        sections.Add(()=>hint.Text=description());
        return new Expander {Header=header,Content=panel,HorizontalAlignment=HorizontalAlignment.Stretch,
            HorizontalContentAlignment=HorizontalAlignment.Stretch};
    }

    void Option(StackPanel group,string name,string? detail,Func<bool> read,Func<bool,Task> change)
    {
        var control=new ToggleSwitch {IsOn=read(),HorizontalAlignment=HorizontalAlignment.Right};
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(control,name);
        control.Toggled+=async (_,_)=>{
            if(!control.IsEnabled || control.IsOn==read()) return;
            control.IsEnabled=false;
            try {await change(control.IsOn);}
            catch {status.Text=$"Could not save {name}.";}
            finally {control.IsOn=read();control.IsEnabled=true;Refresh();}
        };
        group.Children.Add(Line(Labels(name,detail),control));
    }

    UIElement Panel()
    {
        sections.Clear();
        status=Hint(status.Text);
        var stack=new StackPanel {Spacing=8,Margin=new Thickness(24,14,24,20)};
        stack.Children.Add(new TextBlock {Text="DeskLink",Style=(Style)Resources["TitleTextBlockStyle"],Margin=new Thickness(0,0,0,4)});
        var connect=new StackPanel {Spacing=10,Padding=new Thickness(18,14,18,16),CornerRadius=new(8),
            Background=(Brush)Resources["CardBackgroundFillColorDefaultBrush"]};
        var connection=Labels("Home Assistant");
        var state=Hint(discovery);
        connection.Children.Add(state);
        var guide=new StackPanel {Spacing=8};
        var guideButton=new Button();
        connect.Children.Add(Line(connection,guideButton));
        connect.Children.Add(guide);
        void ShowGuide(bool show){
            guide.Visibility=show?Visibility.Visible:Visibility.Collapsed;
            guideButton.Content=show?"Hide setup":"Setup guide";
        }
        guideButton.Click+=(_,_)=>ShowGuide(guide.Visibility!=Visibility.Visible);
        HyperlinkButton Link(string text,string url)=>new() {Content=text,NavigateUri=new Uri(url)};
        guide.Children.Add(Line(Labels("1. Install the integration",
            "In HACS, download DeskLink and restart Home Assistant. Already installed? Skip to step 2."),
            Link("Open HACS","https://my.home-assistant.io/redirect/hacs_repository/?owner=Bin2hellnbak&repository=DeskLink&category=integration")));
        var pair=Labels("2. Pair this PC");
        var instructions=Hint("");
        pair.Children.Add(instructions);
        guide.Children.Add(Line(pair,Link("Devices & services","https://my.home-assistant.io/redirect/integrations/")));
        guide.Children.Add(Link("Setup help and manual installation","https://github.com/Bin2hellnbak/DeskLink#connect"));
        var actions=new StackPanel {Orientation=Orientation.Horizontal,Spacing=10};
        var copy=new Button {Content="Copy pairing key",Style=(Style)Resources["AccentButtonStyle"]};
        copy.Click+=(_,_)=>{
            try {
                var key=bridge.PairingKey;
                if(key.Length==0) return;
                var data=new Windows.ApplicationModel.DataTransfer.DataPackage();
                data.SetText(key);
                status.Text=Windows.ApplicationModel.DataTransfer.Clipboard.SetContentWithOptions(data,new(){IsAllowedInHistory=false,IsRoamable=false})
                    ?"Pairing key copied. Paste it only into Home Assistant.":"Clipboard unavailable. Try again.";
            } catch {status.Text="Clipboard unavailable. Try again.";}
        };
        var reset=new Button {Content="Revoke access"};
        reset.Click+=async (_,_)=>{
            var dialog=new ContentDialog {XamlRoot=stack.XamlRoot,Title="Revoke access?",Content="Remove DeskLink from Home Assistant and pair again to reconnect.",PrimaryButtonText="Revoke",CloseButtonText="Cancel"};
            if(await dialog.ShowAsync()==ContentDialogResult.Primary)
                try {bridge.Revoke();ShowGuide(true);Refresh();status.Text="Access revoked. Copy the new key to pair again.";} catch {status.Text="Could not revoke access.";}
        };
        actions.Children.Add(copy);
        actions.Children.Add(reset);
        connect.Children.Add(actions);
        connect.Children.Add(status);
        bool connected=bridge.Connected;
        ShowGuide(!connected);
        string? pc=null;
        sections.Add(()=>{
            var active=bridge.Connected;
            if(active && !connected){
                ShowGuide(false);
                status.Text="";
            }
            connected=active;
            var message=active?"Connected to Home Assistant":discovery;
            if(state.Text!=message) state.Text=message;
            status.Visibility=string.IsNullOrEmpty(status.Text)?Visibility.Collapsed:Visibility.Visible;
            if(pc==null && bridge.PairingKey.Length>0){
                pc="PC "+bridge.PairingKey[..12];
                instructions.Text=$"Copy the key below. In Devices & services, select {pc} under Discovered and paste the key.";
            }
            copy.IsEnabled=reset.IsEnabled=pc!=null;
        });
        var startup=new ComboBox {Width=165};
        startup.Items.Add("Off");
        startup.Items.Add("Standard");
        startup.Items.Add("High priority");
        var help=new TextBlock {Text="Start silently with Windows. High priority uses Task Scheduler.",
            TextWrapping=TextWrapping.Wrap,FontSize=14,Opacity=.9};
        StartMode active;
        try {active=SignIn.Current();}
        catch {active=StartMode.Off;help.Text="Windows startup status unavailable.";}
        startup.SelectedIndex=(int)active;
        startup.SelectionChanged+=async (_,_)=>{
            var selected=(StartMode)startup.SelectedIndex;
            if(selected==active || !startup.IsEnabled) return;
            startup.IsEnabled=false;
            try
            {
                await Task.Run(()=>SignIn.Apply(selected,active));
                active=selected;
                help.Text=active switch {
                    StartMode.Early=>"High priority startup is enabled. DeskLink runs with normal permissions.",
                    StartMode.Standard=>"Windows will start DeskLink silently at sign-in.",
                    _=>"DeskLink will only start when you open it."
                };
            }
            catch
            {
                startup.SelectedIndex=(int)active;
                help.Text="Startup change cancelled or denied. Check Windows Task Scheduler permissions.";
            }
            finally {startup.IsEnabled=true;}
        };
        var startLabels=Labels("Start at sign-in");
        startLabels.Children.Add(help);
        connect.Children.Add(Line(startLabels,startup));
        if(Update.Installed){
            Option(connect,"Automatically check for updates","Ask before installing. Check at startup and once a day.",
                ()=>Update.Automatic,value=>{Update.Automatic=value;return Task.CompletedTask;});
            var labels=Labels($"DeskLink {Update.Current.ToString(3)}");
            updateText=Hint(updateStatus);
            labels.Children.Add(updateText);
            updateButton=new Button();
            updateButton.Click+=UpdateClick;
            connect.Children.Add(Line(labels,updateButton));
            ShowUpdateStatus(updateStatus);
        }
        stack.Children.Add(connect);

        stack.Children.Add(new TextBlock {Text="Share with Home Assistant",FontSize=18,
            FontWeight=Microsoft.UI.Text.FontWeights.SemiBold,Margin=new Thickness(0,10,0,2)});
        string Active(params (bool on,string name)[] rows) {
            var names=rows.Where(r=>r.on).Select(r=>r.name).ToArray();
            return names.Length==0 ? "Off" : string.Join("  ·  ",names);
        }
        var commands=new StackPanel {Spacing=3};
        stack.Children.Add(Section("Commands","\uE7E8",commands,()=>Active(
            (bridge.Shared.Shutdown,"Shutdown"),(bridge.Shared.Restart,"Restart"),(bridge.Shared.Sleep,"Sleep"),(bridge.Shared.Lock,"Lock"))));
        commands.Children.Add(Hint("Each command adds a button. Shutdown, Restart and Sleep use the delay below."));
        Option(commands,"Shutdown","Also allows the media player to turn off this PC.",()=>bridge.Shared.Shutdown,
            value=>bridge.Share(s=>s with {Shutdown=value}));
        Option(commands,"Restart",null,()=>bridge.Shared.Restart,value=>bridge.Share(s=>s with {Restart=value}));
        Option(commands,"Sleep",null,()=>bridge.Shared.Sleep,value=>bridge.Share(s=>s with {Sleep=value}));
        Option(commands,"Lock","Locks Windows without a countdown.",()=>bridge.Shared.Lock,
            value=>bridge.Share(s=>s with {Lock=value}));
        var power=new Grid {Padding=new Thickness(14,8,14,8),CornerRadius=new(8),Background=(Brush)Resources["CardBackgroundFillColorDefaultBrush"]};
        power.ColumnDefinitions.Add(new());
        power.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        power.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        var delay=new NumberBox {Minimum=1,Maximum=ShutdownCountdown.Maximum,SmallChange=1,
            SpinButtonPlacementMode=NumberBoxSpinButtonPlacementMode.Compact,Width=90,Value=bridge.Countdown.Seconds};
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(delay,"Command delay in seconds");
        var test=new Button {Content="Test notification",Margin=new Thickness(10,0,0,0)};
        ToolTipService.SetToolTip(test,"Preview the buttons safely or cancel a pending command");
        var delayText=new TextBlock {Text="Command delay (seconds)",VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap};
        Grid.SetColumn(delay,1);
        Grid.SetColumn(test,2);
        power.Children.Add(delayText);
        power.Children.Add(delay);
        power.Children.Add(test);
        refreshShutdown=()=>{
            bool pending=bridge.Countdown.Pending;
            power.Visibility=bridge.Shared.Shutdown || bridge.Shared.Restart || bridge.Shared.Sleep || pending ? Visibility.Visible : Visibility.Collapsed;
            delay.IsEnabled=!pending;
            test.Content=pending ? "Cancel command" : "Test notification";
        };
        delay.ValueChanged+=(_,args)=>{
            try {
                if(double.IsFinite(args.NewValue)) bridge.Countdown.Save((int)Math.Round(args.NewValue));
            } catch {status.Text="Could not save the command delay.";}
            if(delay.Value!=bridge.Countdown.Seconds) delay.Value=bridge.Countdown.Seconds;
        };
        test.Click+=(_,_)=>{
            if(bridge.Countdown.Pending) bridge.Countdown.Cancel();
            else if(!bridge.Countdown.Request(()=>true,test:true))
                status.Text="Check Windows notification settings for DeskLink.";
            refreshShutdown();
        };
        commands.Children.Add(power);
        var sensors=new StackPanel {Spacing=2};
        stack.Children.Add(CommandPanel());
        stack.Children.Add(Section("Sensors","\uE9D9",sensors,()=>{
            var share=bridge.Shared;
            int count=new[]{share.Cpu,share.Memory,share.Uptime}.Count(v=>v)+PcSensors.List.Count(s=>share.HasSensor(s.Key));
            return $"{count} of {PcSensors.List.Length+3} enabled";
        }));
        void Heading(string name)=>sensors.Children.Add(new TextBlock {
            Text=name,FontWeight=Microsoft.UI.Text.FontWeights.SemiBold,Margin=new Thickness(4,10,0,2)});
        Heading("System");
        Option(sensors,"CPU usage","Processor load (%)",()=>bridge.Shared.Cpu,value=>bridge.Share(s=>s with {Cpu=value}));
        Option(sensors,"Memory usage","Physical memory in use (%)",()=>bridge.Shared.Memory,value=>bridge.Share(s=>s with {Memory=value}));
        Option(sensors,"Uptime","Time since Windows started",()=>bridge.Shared.Uptime,value=>bridge.Share(s=>s with {Uptime=value}));

        foreach(var group in PcSensors.List.GroupBy(s=>s.Group)) {
            Heading(group.Key);
            foreach(var sensor in group) {
                Option(sensors,sensor.Name,sensor.Detail,()=>bridge.Shared.HasSensor(sensor.Key),
                    value=>bridge.Share(s=>s.WithSensor(sensor.Key,value)));
                if(sensor.Key=="accent_color") {
                    var preview=new StackPanel {Orientation=Orientation.Horizontal,Spacing=8,Margin=new Thickness(4,0,0,6)};
                    var square=new Border {Width=18,Height=18,CornerRadius=new(4)};
                    var code=Hint("");
                    preview.Children.Add(square);
                    preview.Children.Add(code);
                    sensors.Children.Add(preview);
                    sections.Add(()=>{
                        preview.Visibility=Visibility.Collapsed;
                        if(!bridge.Shared.HasSensor("accent_color")) return;
                        try {
                            var hex=PcSensors.Accent();
                            if(hex!=code.Text) {
                                code.Text=hex;
                                square.Background=new SolidColorBrush(Color.FromArgb(255,Convert.ToByte(hex[1..3],16),
                                    Convert.ToByte(hex[3..5],16),Convert.ToByte(hex[5..7],16)));
                            }
                            preview.Visibility=Visibility.Visible;
                        } catch {}
                    });
                }
            }
        }

        var rgb=new StackPanel {Spacing=6};
        stack.Children.Add(Section("RGB","\uE790",rgb,()=>!bridge.Shared.Rgb?"Off":
            SimpleSyncClient.Running?"SimpleSyncRGB · Connected":"SimpleSyncRGB · Not running"));
        Option(rgb,"Control SimpleSyncRGB","Share PC RGB with Home Assistant. Colours and devices are managed in SimpleSyncRGB.",
            ()=>bridge.Shared.Rgb,value=>bridge.Share(s=>s with {Rgb=value}));
        var fadeControl=new StackPanel();
        Option(fadeControl,"RGB effect fade time","Let Home Assistant change the duration of lighting transitions.",
            ()=>bridge.Shared.RgbFade,value=>bridge.Share(s=>s with {RgbFade=value}));
        Option(fadeControl,"Follow effects","Allow PC RGB to follow your Windows accent or primary display. Screen colours stay on this PC.",
            ()=>bridge.Shared.RgbAccent,value=>bridge.Share(s=>s with {RgbAccent=value}));
        sections.Add(()=>fadeControl.Visibility=bridge.Shared.Rgb?Visibility.Visible:Visibility.Collapsed);
        rgb.Children.Add(fadeControl);
        var openRgb=new Button {Content="Open SimpleSyncRGB"};
        sections.Add(()=>openRgb.Content=SimpleSyncClient.Installed?"Open SimpleSyncRGB":"Get SimpleSyncRGB");
        openRgb.Click+=async (_,_)=>{
            try {
                if(SimpleSyncClient.Installed) SimpleSyncClient.Open();
                else await Windows.System.Launcher.LaunchUriAsync(new Uri("https://github.com/Bin2hellnbak/SimpleSyncRGB/releases/latest"));
            } catch {status.Text="Could not open SimpleSyncRGB.";}
        };
        rgb.Children.Add(openRgb);

        var media=new StackPanel {Spacing=3};
        stack.Children.Add(Section("Media","\uE8D6",media,()=>Active((Media.Enabled,"Media player"),(bridge.Shared.Output,"Audio output"))));
        Option(media,"Media player","Playback, media details, volume and power-on requests.",()=>Media.Enabled,async value=>{
            Media.Enable(value);
            await bridge.MediaChanged();
        });
        Option(media,"Audio output","List and switch Windows playback devices.",()=>bridge.Shared.Output,value=>bridge.Share(s=>s with {Output=value}));
        stack.Children.Add(ProfilePanel());

        var quit=new Button {Content="Quit DeskLink",HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,6,0,0)};
        quit.Click+=(_,_)=>Quit();
        stack.Children.Add(quit);
        return new ScrollViewer {Content=stack,HorizontalScrollMode=ScrollMode.Disabled};
    }
}
