using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;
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
    readonly TextBlock status = new(){ TextWrapping=TextWrapping.Wrap, MaxLines=3 };
    readonly TextBlock summary = new(){FontSize=16};
    readonly Border swatch = new(){Width=32,Height=32,CornerRadius=new(16)};
    readonly DispatcherTimer timer = new(){Interval=TimeSpan.FromSeconds(2)};
    const string Startup = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        if (!instance.WaitOne(0)) { if (!Environment.GetCommandLineArgs().Contains("--startup")) Tray.Wake(); Exit(); return; }
        window = new Window {Title="DeskLink", SystemBackdrop=new MicaBackdrop()};
        window.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory,"DeskLink.ico"));
        window.AppWindow.Closing += (_,e) => { if(!quitting) { e.Cancel=true; Hide(); } };
        tray = new Tray(WindowNative.GetWindowHandle(window),Show,()=>window.DispatcherQueue.TryEnqueue(Quit));
        cancel=new();
        var queue=window.DispatcherQueue;
        running=Task.Run(()=>bridge.Run(s=>queue.TryEnqueue(()=>status.Text=s),cancel.Token));
        timer.Tick += (_,_)=>Refresh();
        if (!Environment.GetCommandLineArgs().Contains("--startup")) Show();
    }

    bool quitting;
    async void Quit()
    {
        if(quitting) return;
        quitting=true;
        timer.Stop();
        tray.Dispose();
        cancel?.Cancel();
        await Task.WhenAny(running,Task.Delay(1500));
        Exit();
    }

    void Show()
    {
        if (window.Content==null)
        {
            window.Content=Panel();
            double scale=Tray.GetDpiForWindow(WindowNative.GetWindowHandle(window))/96.0;
            window.AppWindow.Resize(new SizeInt32((int)(516*scale),(int)(570*scale)));
        }
        Refresh();
        timer.Start();
        window.AppWindow.Show();
        window.Activate();
    }

    void Hide() { timer.Stop(); window.AppWindow.Hide(); }

    void Refresh()
    {
        try
        {
            var s=Lighting.Read();
            summary.Text=$"{(s.Enabled?"On":"Off")}  ·  {s.Level}%  ·  {(s.Accent?"Accent":$"#{s.R:X2}{s.G:X2}{s.B:X2}")}";
            swatch.Background=new SolidColorBrush(Color.FromArgb(255,(byte)s.R,(byte)s.G,(byte)s.B));
        }
        catch { summary.Text="Settings unavailable"; }
    }

    UIElement Panel()
    {
        var stack=new StackPanel {Spacing=14,Margin=new Thickness(24,16,24,20)};
        stack.Children.Add(new TextBlock {Text="DeskLink",Style=(Style)Resources["TitleTextBlockStyle"]});
        var row=new StackPanel {Orientation=Orientation.Horizontal,Spacing=12};
        summary.VerticalAlignment=VerticalAlignment.Center;
        row.Children.Add(swatch);
        row.Children.Add(summary);
        var settings=new Button {Content="Dynamic Lighting",HorizontalAlignment=HorizontalAlignment.Right};
        settings.Click+=async (_,_)=>await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:personalization-lighting"));
        var card=new Grid {Padding=new Thickness(14), CornerRadius=new(8),
            Background=(Brush)Resources["CardBackgroundFillColorDefaultBrush"]};
        card.ColumnDefinitions.Add(new()); card.ColumnDefinitions.Add(new(){Width=GridLength.Auto}); Grid.SetColumn(settings,1); card.Children.Add(row);
        card.Children.Add(settings);
        stack.Children.Add(card);
        var toggle=new ToggleSwitch {IsOn=Media.Enabled,HorizontalAlignment=HorizontalAlignment.Right};
        var player=new Grid {Padding=new Thickness(14,8,14,8),CornerRadius=new(8),Background=card.Background};
        var label=new StackPanel {VerticalAlignment=VerticalAlignment.Center};
        label.Children.Add(new TextBlock {Text="Media player",FontSize=16});
        label.Children.Add(new TextBlock {Text="Playback, audio outputs and PC shutdown",FontSize=12,Opacity=.75});
        player.Children.Add(label);
        player.Children.Add(toggle);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle,"Media player");
        toggle.Toggled+=(_,_)=>{
            if(toggle.IsOn==Media.Enabled) return;
            try {
                Media.Enable(toggle.IsOn);

            } catch { toggle.IsOn=Media.Enabled;status.Text="Could not save media settings."; }
        };
        stack.Children.Add(player);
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
        var startup=new CheckBox {Content="Start silently at sign-in",IsChecked=Registry.CurrentUser.OpenSubKey(Startup)?.GetValue("DeskLink")!=null};
        startup.Click+=(_,_)=>{
            try {
                using var key=Registry.CurrentUser.CreateSubKey(Startup);
                if (startup.IsChecked==true) key.SetValue("DeskLink",$"\"{Environment.ProcessPath}\" --startup");
                else key.DeleteValue("DeskLink",false);
            } catch {startup.IsChecked=!startup.IsChecked;status.Text="Cannot change startup settings.";}
        };
        var quit=new Button {Content="Quit DeskLink",HorizontalAlignment=HorizontalAlignment.Right};
        quit.Click+=(_,_)=>Quit();
        var footer=new Grid();
        footer.Children.Add(startup);
        footer.Children.Add(quit);
        stack.Children.Add(footer);
        return new ScrollViewer {Content=stack};
    }
}
