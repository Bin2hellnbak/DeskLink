using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DeskLink;

public partial class App
{
    Action? refreshProfiles;

    bool switchingProfile;

    async void SwitchTrayProfile(string name)
    {
        if(quitting || switchingProfile || !bridge.Shared.Display) return;
        switchingProfile=true;
        bool applied=false;
        try {
            var token=cancel!.Token;
            applied=await Task.Run(()=>bridge.Profiles.Switch(name,()=>!token.IsCancellationRequested && bridge.Shared.Display));
        }
        catch { /* Show the same recovery guidance for driver or verification errors. */ }
        finally {switchingProfile=false;}
        if(quitting) return;
        if(!applied){
            status.Text=$"Could not apply “{name}”. Check your displays and saved profile.";
            RequestShow();
        }
        if(window.Content!=null) Refresh();
    }

    UIElement ProfilePanel()
    {
        var profiles=bridge.Profiles;
        var panel=new StackPanel {Spacing=10};
        var section=Section("Display profiles","\uE7F8",panel,()=>bridge.Shared.Display ? "Shared with Home Assistant" : "Local only");
        Option(panel,"Display profile","Show saved profiles in the tray and Home Assistant. Local shortcuts always work.",()=>bridge.Shared.Display,
            value=>bridge.Share(s=>s with {Display=value}));
        var summary=new TextBlock {TextWrapping=TextWrapping.Wrap,FontSize=13};
        var feedback=new TextBlock {TextWrapping=TextWrapping.Wrap,FontSize=14,Visibility=Visibility.Collapsed};
        var first=new StackPanel {Orientation=Orientation.Horizontal,Spacing=8};
        var save=new Button {Content="Save current layout",Style=(Style)Resources["AccentButtonStyle"]};
        var settings=new Button {Content="Display settings"};
        first.Children.Add(save);
        first.Children.Add(settings);
        settings.Click+=async (_,_)=>await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:display"));
        var picker=new ComboBox {HorizontalAlignment=HorizontalAlignment.Stretch,PlaceholderText="Choose a saved profile"};
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(picker,"Saved display profiles");
        var actions=new StackPanel {Orientation=Orientation.Horizontal,Spacing=8};
        var apply=new Button {Content="Apply"};
        var overwrite=new Button {Content="Update"};
        ToolTipService.SetToolTip(overwrite,"Replace this profile with the current Windows display settings");
        var details=new TextBlock {FontSize=14,TextWrapping=TextWrapping.Wrap};
        var rename=new Button {Content="Rename"};
        var delete=new Button {Content="Delete"};
        actions.Children.Add(apply);
        actions.Children.Add(overwrite);
        actions.Children.Add(rename);
        actions.Children.Add(delete);
        var copy=new Button {Content="Copy command"};
        ToolTipService.SetToolTip(copy,"Copy a command for this profile to use in Logitech G HUB");
        actions.Children.Add(copy);
        actions.Spacing=5;
        foreach(var button in new[]{apply,overwrite,rename,delete,copy}) button.Padding=new Thickness(9,6,9,6);
        panel.Children.Add(summary);
        panel.Children.Add(first);
        panel.Children.Add(picker);
        panel.Children.Add(details);
        panel.Children.Add(actions);
        panel.Children.Add(feedback);

        void Report(string text)
        {
            feedback.Text=text;
            feedback.Visibility=Visibility.Visible;
        }
        string[] names=[];
        void Update()
        {
            var state=profiles.State;
            summary.Text=profiles.Damaged ? "Could not read display-profiles.json. Changes are disabled to protect your profiles." :
                state.Options.Length==0 ? "Arrange your displays in Windows, then save the layout to make it available in Home Assistant." :
                !state.Online ? "Waiting for Windows display information" :
                state.Current==null ? "Current layout is unsaved" : "Current profile · "+state.Current;
            save.IsEnabled=!profiles.Damaged;
            picker.Visibility=actions.Visibility=state.Options.Length==0 ? Visibility.Collapsed : Visibility.Visible;
            if(!names.SequenceEqual(state.Options))
            {
                var old=picker.SelectedItem as string;
                names=state.Options;
                picker.ItemsSource=names;
                picker.SelectedItem=old!=null && names.Contains(old) ? old : state.Current??names.FirstOrDefault();
            }
            details.Text=profiles.Describe(picker.SelectedItem as string);
            details.Visibility=details.Text.Length==0 ? Visibility.Collapsed : Visibility.Visible;
            overwrite.IsEnabled=state.Online && picker.SelectedItem!=null;
            copy.IsEnabled=rename.IsEnabled=delete.IsEnabled=picker.SelectedItem!=null;
            apply.IsEnabled=state.Online && picker.SelectedItem is string target && target!=state.Current;
        }
        picker.SelectionChanged+=(_,_)=>Update();
        refreshProfiles=Update;
        Update();

        async Task Edit(string? original,bool remove,bool replace=false)
        {
            var name=new TextBox {PlaceholderText="e.g. Desk or TV",Text=original??"",MaxLength=64};
            var dialog=new ContentDialog {
                XamlRoot=panel.XamlRoot,
                Title=replace ? "Update display profile?" : remove ? "Delete display profile?" : original==null ? "Save current layout" : "Rename display profile",
                Content=replace ? $"Replace “{original}” with the current layout, scale and supported HDR settings? The profile name will stay the same." : remove ? $"Remove “{original}” from DeskLink and Home Assistant? Your displays will stay as they are." : name,
                PrimaryButtonText=replace ? "Update" : remove ? "Delete" : "Save",CloseButtonText="Cancel",
                DefaultButton=remove || replace ? ContentDialogButton.Close : ContentDialogButton.Primary
            };
            if(await dialog.ShowAsync()!=ContentDialogResult.Primary) return;
            string? requested=remove ? null : name.Text.Trim();
            section.IsEnabled=false;
            try
            {
                await Task.Run(()=>profiles.Edit(original,requested,replace));
                Update();
                if(requested!=null) picker.SelectedItem=requested.Normalize();
                Report(remove ? "Profile deleted." : "Profile saved.");
            }
            catch(ArgumentException ex) {Report(ex.Message);}
            catch {Report("Could not save changes. Check the displays and your profile folder.");}
            finally {section.IsEnabled=true;}
        }
        copy.Click+=(_,_)=>{
            if(picker.SelectedItem is not string target) return;
            try {
                var data=new Windows.ApplicationModel.DataTransfer.DataPackage();
                data.SetText($"\"{Environment.ProcessPath}\" --display-profile \"{target}\"");
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
                Report("Command copied. Use the path and arguments in your shortcut.");
            } catch {Report("Clipboard unavailable.");}
        };
        save.Click+=async (_,_)=>await Edit(null,false);
        overwrite.Click+=async (_,_)=>{if(picker.SelectedItem is string s) await Edit(s,false,true);};
        rename.Click+=async (_,_)=>{if(picker.SelectedItem is string s) await Edit(s,false);};
        delete.Click+=async (_,_)=>{if(picker.SelectedItem is string s) await Edit(s,true);};
        apply.Click+=async (_,_)=>{
            if(picker.SelectedItem is not string target) return;
            section.IsEnabled=false;
            Report("Checking displays…");
            try {
                bool ok=await Task.Run(()=>profiles.Switch(target,()=>true));
                Report(ok ? "Profile applied." : "Could not verify this profile. Check the displays, scale, refresh rate and HDR settings.");
            }
            finally {section.IsEnabled=true;}
        };
        return section;
    }
}
