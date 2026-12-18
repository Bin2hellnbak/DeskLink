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
        tray = new Tray(WindowNative.GetWindowHandle(window),RequestShow,()=>window.DispatcherQueue.TryEnqueue(Quit),bridge.Profiles.Changed);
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
            window.AppWindow.Resize(new SizeInt32((int)(552*scale),(int)(760*scale)));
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
    UIElement Panel()
    {
        // Never reuse a control that an incomplete visual tree may still own.
        rgbRows.Clear();
        status=new TextBlock {Text=status.Text,TextWrapping=TextWrapping.Wrap,MaxLines=3};
        summary=new TextBlock {FontSize=14,Opacity=.9,TextWrapping=TextWrapping.Wrap};
        swatch=new Border {Width=32,Height=32,CornerRadius=new(16)};
        var stack=new StackPanel {Spacing=14,Margin=new Thickness(24,16,24,20)};
        stack.Children.Add(new TextBlock {Text="DeskLink",Style=(Style)Resources["TitleTextBlockStyle"]});
        var row=new StackPanel {Orientation=Orientation.Horizontal,Spacing=12,VerticalAlignment=VerticalAlignment.Center};
        swatch.VerticalAlignment=VerticalAlignment.Center;
        row.Children.Add(swatch);
        var windowsLabels=new StackPanel();
        var link=new HyperlinkButton {Content="Windows Dynamic Lighting",FontSize=16,Padding=new Thickness(0)};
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
        var card=new Grid {Padding=new Thickness(14,8,14,8), CornerRadius=new(8),
            Background=(Brush)Resources["CardBackgroundFillColorDefaultBrush"]};
        card.ColumnDefinitions.Add(new()); card.ColumnDefinitions.Add(new(){Width=GridLength.Auto}); Grid.SetColumn(settings,1); card.Children.Add(row);
        card.Children.Add(settings);
        stack.Children.Add(card);
        void AddLighting(string name,VendorLight light)
        {
            var control=new ToggleSwitch {IsOn=light.Enabled,HorizontalAlignment=HorizontalAlignment.Right};
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(control,name);
            var item=new Grid {Padding=new Thickness(14,8,14,8),CornerRadius=new(8),Background=card.Background};
            item.ColumnDefinitions.Add(new());
            item.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            var labels=new StackPanel {VerticalAlignment=VerticalAlignment.Center};
            labels.Children.Add(new TextBlock {Text=name,FontSize=16});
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
                    await Task.Run(()=>light.Enable(value));
                    hint.Text=light.Status;
                }
                catch {control.IsOn=light.Enabled;status.Text="Could not save lighting settings.";}
                finally {control.IsEnabled=true;}
            };
            stack.Children.Add(item);
        }
        AddLighting("Corsair iCUE",bridge.Corsair);
        AddLighting("Razer Chroma",bridge.Razer);
        AddLighting("ASUS Aura · Motherboard and GPU",bridge.Aura);
        var toggle=new ToggleSwitch {IsOn=Media.Enabled,HorizontalAlignment=HorizontalAlignment.Right};
        var player=new Grid {Padding=new Thickness(14,8,14,8),CornerRadius=new(8),Background=card.Background};
        player.ColumnDefinitions.Add(new());
        player.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        Grid.SetColumn(toggle,1);
        var label=new StackPanel {VerticalAlignment=VerticalAlignment.Center};
        label.Children.Add(new TextBlock {Text="Media player",FontSize=16});
        label.Children.Add(new TextBlock {Text="Playback, announcements and PC shutdown",TextWrapping=TextWrapping.Wrap,FontSize=14,Opacity=.9});
        player.Children.Add(label);
        player.Children.Add(toggle);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle,"Media player");
        toggle.Toggled+=async (_,_)=>{
            if(toggle.IsOn==Media.Enabled) return;
            try {
                Media.Enable(toggle.IsOn);
                await bridge.MediaChanged();

            } catch { toggle.IsOn=Media.Enabled;status.Text="Could not save media settings."; }
        };
        stack.Children.Add(player);
        var power=new Grid {Padding=new Thickness(14,8,14,8),CornerRadius=new(8),Background=card.Background};
        power.ColumnDefinitions.Add(new());
        power.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        power.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        var delay=new NumberBox {Minimum=1,Maximum=ShutdownCountdown.Maximum,SmallChange=1,
            SpinButtonPlacementMode=NumberBoxSpinButtonPlacementMode.Compact,Width=90,Value=bridge.Countdown.Seconds};
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(delay,"Shutdown delay in seconds");
        var test=new Button {Content="Test notification",Margin=new Thickness(10,0,0,0)};
        ToolTipService.SetToolTip(test,"Preview the buttons safely or cancel a pending shutdown");
        var delayText=new TextBlock {Text="Shutdown delay (seconds)",VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap};
        Grid.SetColumn(delay,1);
        Grid.SetColumn(test,2);
        power.Children.Add(delayText);
        power.Children.Add(delay);
        power.Children.Add(test);
        refreshShutdown=()=>{
            bool pending=bridge.Countdown.Pending;
            power.Visibility=Media.Enabled || pending ? Visibility.Visible : Visibility.Collapsed;
            delay.IsEnabled=!pending;
            test.Content=pending ? "Cancel shutdown" : "Test notification";
        };
        delay.ValueChanged+=(_,args)=>{
            try {
                if(double.IsFinite(args.NewValue)) bridge.Countdown.Save((int)Math.Round(args.NewValue));
            } catch {status.Text="Could not save the shutdown delay.";}
            if(delay.Value!=bridge.Countdown.Seconds) delay.Value=bridge.Countdown.Seconds;
        };
        test.Click+=(_,_)=>{
            if(bridge.Countdown.Pending) bridge.Countdown.Cancel();
            else if(!bridge.Countdown.Request(()=>true,test:true))
                status.Text="Check Windows notification settings for DeskLink.";
            refreshShutdown();
        };
        toggle.Toggled+=(_,_)=>refreshShutdown();
        stack.Children.Add(power);
        stack.Children.Add(ProfilePanel());
        stack.Children.Add(new TextBlock {Text="Home Assistant",Style=(Style)Resources["SubtitleTextBlockStyle"]});
        stack.Children.Add(status);
        stack.Children.Add(new TextBlock {Text="Select DeskLink in Devices & services and paste your pairing key. Keep the key private.",TextWrapping=TextWrapping.Wrap});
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
        stack.Children.Add(actions);
        var startup=new ComboBox {Header="Start at sign-in",Width=240};
        startup.Items.Add("Off");
        startup.Items.Add("Standard");
        startup.Items.Add("High priority");
        var help=new TextBlock {Text="Both modes start silently. High priority uses Task Scheduler to start earlier at sign-in.",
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
        var quit=new Button {Content="Quit DeskLink",HorizontalAlignment=HorizontalAlignment.Right};
        quit.Click+=(_,_)=>Quit();
        var footer=new Grid();
        footer.Children.Add(startup);
        footer.Children.Add(quit);
        quit.VerticalAlignment=VerticalAlignment.Bottom;
        stack.Children.Add(footer);
        stack.Children.Add(help);
        return new ScrollViewer {Content=stack};
    }
}
