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
    TextBlock status = new(){ TextWrapping=TextWrapping.Wrap, MaxLines=3 };
    TextBlock summary = null!;
    Border swatch = null!;
    readonly DispatcherTimer timer = new(){Interval=TimeSpan.FromSeconds(2)};

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        if(Environment.GetCommandLineArgs() is [_, "--aura-worker"]) {
            AuraDriver.RunWorker();
            Exit();
            return;
        }
        if (ProfileCommand.Handle(Environment.GetCommandLineArgs())) { Exit(); return; }
        if (DisplayGuard.Handle(Environment.GetCommandLineArgs())) { Exit(); return; }
        if (SignIn.HandleHelper(Environment.GetCommandLineArgs())) { Exit(); return; }
        if (!instance.WaitOne(0)) { if (!Environment.GetCommandLineArgs().Contains("--startup")) Tray.Wake(); Exit(); return; }
        window = new Window {Title="DeskLink", SystemBackdrop=new MicaBackdrop()};
        window.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory,"DeskLink.ico"));
        window.AppWindow.Closing += (_,e) => { if(!quitting) { e.Cancel=true; Hide(); } };
        tray = new Tray(WindowNative.GetWindowHandle(window),RequestShow,()=>window.DispatcherQueue.TryEnqueue(Quit),bridge.DevicesChanged,bridge.PowerChanged,bridge.SessionChanged);
        bridge.Notice.Register(bridge.Countdown);
        cancel=new();
        var queue=window.DispatcherQueue;
        running=Task.WhenAll(
            Task.Run(()=>bridge.Run(s=>queue.TryEnqueue(()=>status.Text=s),cancel.Token)),
            Task.Run(()=>ProfileCommand.Listen(bridge.Profiles,cancel.Token)));
        timer.Tick += async (_,_)=>{
            if(bridge.Profiles.State.Options.Length!=0) await Task.Run(bridge.Profiles.Refresh);
            Refresh();
        };
        if (!Environment.GetCommandLineArgs().Contains("--startup")) RequestShow();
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

    readonly List<(VendorLight light,TextBlock label)> rgbRows=new();
    void Refresh()
    {
        refreshProfiles?.Invoke();
        refreshShutdown?.Invoke();
        foreach(var update in sections) update();
        foreach(var row in rgbRows) row.label.Text=row.light.Status;
        try
        {
            swatch.Visibility=bridge.DynamicEnabled ? Visibility.Visible : Visibility.Collapsed;
            if(!bridge.DynamicEnabled) {summary.Text="Off · Leave Windows settings unchanged";return;}
            var s=Lighting.Read();
            summary.Text=$"{(s.Enabled?"On":"Off")}  ·  {s.Level}%  ·  {(s.Accent?"Accent":$"#{s.R:X2}{s.G:X2}{s.B:X2}")}";
            swatch.Background=new SolidColorBrush(Color.FromArgb(255,(byte)s.R,(byte)s.G,(byte)s.B));
        }
        catch { summary.Text="Settings unavailable"; }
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
        rgbRows.Clear();
        sections.Clear();
        status=Hint(status.Text);
        summary=Hint("");
        swatch=new Border {Width=24,Height=24,CornerRadius=new(12)};
        var stack=new StackPanel {Spacing=8,Margin=new Thickness(24,14,24,20)};
        stack.Children.Add(new TextBlock {Text="DeskLink",Style=(Style)Resources["TitleTextBlockStyle"],Margin=new Thickness(0,0,0,4)});
        var connect=new StackPanel {Spacing=10,Padding=new Thickness(18,14,18,16),CornerRadius=new(8),
            Background=(Brush)Resources["CardBackgroundFillColorDefaultBrush"]};
        var connection=Labels("Home Assistant");
        connection.Children.Add(status);
        connect.Children.Add(connection);
        connect.Children.Add(Hint("To pair, choose DeskLink in Devices & services and paste your private key."));
        var actions=new StackPanel {Orientation=Orientation.Horizontal,Spacing=10};
        var copy=new Button {Content="Copy pairing key",Style=(Style)Resources["AccentButtonStyle"]};
        copy.Click+=(_,_)=>{
            try {
                if(bridge.PairingKey.Length==0) return;
                var data=new Windows.ApplicationModel.DataTransfer.DataPackage();
                data.SetText(bridge.PairingKey);
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContentWithOptions(data,new(){IsAllowedInHistory=false,IsRoamable=false});
                status.Text="Key copied · PC "+bridge.PairingKey[..12];
            } catch {status.Text="Clipboard unavailable";}
        };
        var reset=new Button {Content="Revoke access"};
        reset.Click+=async (_,_)=>{
            var dialog=new ContentDialog {XamlRoot=stack.XamlRoot,Title="Revoke access?",Content="Remove DeskLink from Home Assistant and pair again to reconnect.",PrimaryButtonText="Revoke",CloseButtonText="Cancel"};
            if(await dialog.ShowAsync()==ContentDialogResult.Primary)
                try {bridge.Revoke();status.Text="Access revoked. Copy the new key to pair again.";} catch {status.Text="Could not revoke access.";}
        };
        actions.Children.Add(copy);
        actions.Children.Add(reset);
        connect.Children.Add(actions);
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
        Option(commands,"Lock","Fades RGB and locks Windows without a countdown.",()=>bridge.Shared.Lock,
            value=>bridge.Share(s=>s with {Lock=value}));
        var lighting=new StackPanel {Spacing=5};
        var row=new StackPanel {Orientation=Orientation.Horizontal,Spacing=12,VerticalAlignment=VerticalAlignment.Center};
        swatch.VerticalAlignment=VerticalAlignment.Center;
        row.Children.Add(swatch);
        var windowsLabels=new StackPanel();
        var link=new HyperlinkButton {Content="Windows Dynamic Lighting",FontSize=15,Padding=new Thickness(0)};
        link.Click+=async (_,_)=>await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:personalization-lighting"));
        windowsLabels.Children.Add(link);
        windowsLabels.Children.Add(summary);
        row.Children.Add(windowsLabels);
        var settings=new ToggleSwitch {IsOn=bridge.DynamicEnabled,HorizontalAlignment=HorizontalAlignment.Right};
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(settings,"Windows Dynamic Lighting");
        settings.Toggled+=async (_,_)=>{
            if(settings.IsOn==bridge.DynamicEnabled) return;
            settings.IsEnabled=false;
            try {await bridge.EnableDynamic(settings.IsOn);Refresh();}
            catch {settings.IsOn=bridge.DynamicEnabled;status.Text="Could not save lighting settings.";}
            finally {settings.IsEnabled=true;}
        };
        var card=new Grid {Padding=new Thickness(12,6,12,6), CornerRadius=new(8),
            Background=(Brush)Resources["CardBackgroundFillColorDefaultBrush"]};
        card.ColumnDefinitions.Add(new()); card.ColumnDefinitions.Add(new(){Width=GridLength.Auto}); Grid.SetColumn(settings,1); card.Children.Add(row);
        card.Children.Add(settings);
        lighting.Children.Add(card);
        void AddLighting(string name,VendorLight light)
        {
            var control=new ToggleSwitch {IsOn=light.Enabled,HorizontalAlignment=HorizontalAlignment.Right};
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(control,name);
            var item=new Grid {Padding=new Thickness(12,6,12,6),CornerRadius=new(8),Background=card.Background};
            item.ColumnDefinitions.Add(new());
            item.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            var labels=new StackPanel {VerticalAlignment=VerticalAlignment.Center};
            labels.Children.Add(new TextBlock {Text=name,FontSize=15});
            var hint=new TextBlock {Text=light.Status,FontSize=14,Opacity=.9,TextWrapping=TextWrapping.Wrap};
            rgbRows.Add((light,hint));
            labels.Children.Add(hint);
            item.Children.Add(labels);
            Grid.SetColumn(control,1);
            item.Children.Add(control);
            control.Toggled+=async (_,_)=>{
                if(control.IsOn==light.Enabled) return;
                control.IsEnabled=false;
                try {
                    bool value=control.IsOn;
                    await Task.Run(()=>bridge.SetVendor(light,value));
                    Refresh();
                }
                catch {control.IsOn=light.Enabled;status.Text="Could not save lighting settings.";}
                finally {control.IsEnabled=true;}
            };
            lighting.Children.Add(item);
            if(light.Devices is not { } devices) return;
            var list=new StackPanel {Spacing=6};
            var picker=new Expander {Content=list,HorizontalAlignment=HorizontalAlignment.Stretch,
                HorizontalContentAlignment=HorizontalAlignment.Stretch,Margin=new Thickness(12,0,0,4)};
            string? signature=null;
            void UpdateList()
            {
                picker.Visibility=light.Enabled?Visibility.Visible:Visibility.Collapsed;
                if(!light.Enabled) return;
                var items=devices.Items;
                var next=light.State?.Controlled+"|"+string.Join("|",items.Select(d=>d.Key+devices.Enabled(d)+devices.Conflict(d)+d.Detail));
                if(next==signature) return;
                signature=next;
                list.Children.Clear();
                picker.Header=items.Length==0?"Devices":$"Devices · {items.Count(devices.Enabled)} of {items.Length} selected";
                if(items.Length==0) {
                    list.Children.Add(Hint(light==bridge.Aura
                        ? "Set PC RGB to discover devices. Individual switches require DeskLink Aura 2.20 or later."
                        : "Set PC RGB to connect and discover lighting devices."));
                }
                if(light.State?.Controlled==true) {
                    var rescan=new Button {Content="Refresh devices"};
                    rescan.Click+=async (_,_)=>{
                        rescan.IsEnabled=false;
                        try {await Task.Run(light.Rescan);}
                        catch {status.Text="Could not refresh lighting devices.";}
                        finally {rescan.IsEnabled=true;Refresh();}
                    };
                    list.Children.Add(rescan);
                }
                foreach(var d in items) {
                    if(devices.Conflict(d) is string reason) list.Children.Add(Labels(d.Name,reason));
                    else Option(list,d.Name,d.Detail,()=>devices.Enabled(d),
                        on=>Task.Run(()=>light.SelectDevice(d,on)));
                }
            }
            sections.Add(UpdateList);
            UpdateList();
            lighting.Children.Add(picker);
        }
        AddLighting("Corsair iCUE",bridge.Corsair);
        AddLighting("Razer Chroma",bridge.Razer);
        AddLighting("ASUS Aura",bridge.Aura);
        var power=new Grid {Padding=new Thickness(14,8,14,8),CornerRadius=new(8),Background=card.Background};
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
        stack.Children.Add(Section("RGB","\uE790",rgb,()=>!bridge.Shared.Rgb ? "Off" :
            Active((bridge.DynamicEnabled,"Windows"),(bridge.Corsair.Enabled,"iCUE"),(bridge.Razer.Enabled,"Chroma"),(bridge.Aura.Enabled,"Aura"))));
        Option(rgb,"PC RGB","Share one light for the enabled systems below.",()=>bridge.Shared.Rgb,value=>bridge.Share(s=>s with {Rgb=value}));
        rgb.Children.Add(lighting);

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
