using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DeskLink;

public partial class App
{
    UIElement CommandPanel()
    {
        var store=bridge.Custom;
        var panel=new StackPanel {Spacing=10};
        var section=Section("Custom commands","\uE756",panel,()=>{
            var items=store.Items;
            return items.Count==0 ? "Add buttons for Home Assistant" : $"{items.Count(c=>c.Enabled)} of {items.Count} enabled";
        });
        panel.Children.Add(Hint("Each enabled command adds a button to Home Assistant. Pressing it runs the command immediately as your Windows user."));
        var list=new StackPanel {Spacing=8};
        var add=new Button {Content="Add command",Style=(Style)Resources["AccentButtonStyle"]};
        var feedback=Hint("");
        feedback.Visibility=Visibility.Collapsed;
        panel.Children.Add(list);
        panel.Children.Add(add);
        panel.Children.Add(feedback);
        void Error(string message)
        {
            feedback.Text=message;
            feedback.Visibility=Visibility.Visible;
        }

        async Task Edit(CustomCommand? original,bool remove=false)
        {
            var name=new TextBox {Header="Button name",PlaceholderText="Open Notepad",
                MaxLength=CustomCommands.NameLimit,Text=original?.Name??""};
            var line=new TextBox {Header="Command line",PlaceholderText="notepad.exe",
                Text=original?.Line??"",MaxLength=CustomCommands.LineLimit,TextWrapping=TextWrapping.Wrap,
                AcceptsReturn=false,IsSpellCheckEnabled=false,IsTextPredictionEnabled=false};
            var enabled=new ToggleSwitch {Header="Show in Home Assistant",IsOn=original?.Enabled??false};
            var content=new StackPanel {Spacing=12};
            content.Children.Add(name);
            content.Children.Add(line);
            content.Children.Add(Hint("Use Windows Command Prompt syntax. Runs from your user folder. Only add commands you trust. Home Assistant receives the name and button ID."));
            content.Children.Add(enabled);
            var problem=Hint("");
            content.Children.Add(problem);
            var dialog=new ContentDialog {
                XamlRoot=panel.XamlRoot,Title=remove?"Delete command?":original==null?"Add command":"Edit command",
                Content=remove?$"Remove “{original!.Name}” from DeskLink and Home Assistant?":content,
                PrimaryButtonText=remove?"Delete":"Save",CloseButtonText="Cancel",
                DefaultButton=remove?ContentDialogButton.Close:ContentDialogButton.Primary
            };
            void Validate()
            {
                string? issue=store.Validate(name.Text,line.Text,original?.Id);
                dialog.IsPrimaryButtonEnabled=issue==null;
                problem.Text=issue??"";
                problem.Visibility=issue==null?Visibility.Collapsed:Visibility.Visible;
            }
            if(!remove) {
                name.TextChanged+=(_,_)=>Validate();
                line.TextChanged+=(_,_)=>Validate();
                dialog.IsPrimaryButtonEnabled=original!=null;
            }
            try {
                if(await dialog.ShowAsync()!=ContentDialogResult.Primary) return;
                if(remove) store.Delete(original!.Id);
                else store.Save(original?.Id,name.Text,line.Text,enabled.IsOn);
                Populate();
            } catch {Error("Could not save the command. Check your settings and try again.");}
        }

        void Populate()
        {
            list.Children.Clear();
            feedback.Visibility=Visibility.Collapsed;
            add.IsEnabled=!store.Damaged && store.Items.Count<128;
            if(store.Damaged) Error("Could not read custom commands. They are disabled to protect your saved settings.");
            foreach(var item in store.Items) {
                var toggle=new ToggleSwitch {IsOn=item.Enabled};
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle,item.Name);
                var edit=new Button {Content="Edit"};
                var delete=new Button {Content=new FontIcon {Glyph="\uE74D",FontSize=15}};
                ToolTipService.SetToolTip(delete,"Delete command");
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(delete,"Delete "+item.Name);
                var actions=new StackPanel {Orientation=Orientation.Horizontal,Spacing=6,VerticalAlignment=VerticalAlignment.Center};
                actions.Children.Add(toggle);
                actions.Children.Add(edit);
                actions.Children.Add(delete);
                list.Children.Add(Line(Labels(item.Name),actions));
                edit.Click+=async (_,_)=>await Edit(item);
                delete.Click+=async (_,_)=>await Edit(item,true);
                toggle.Toggled+=(_,_)=>{
                    if(toggle.IsOn==item.Enabled) return;
                    try {
                        store.Save(item.Id,item.Name,item.Line,toggle.IsOn);
                        Populate();
                    } catch {
                        toggle.IsOn=item.Enabled;
                        Error("Could not change the command.");
                    }
                };
            }
            if(panel.XamlRoot!=null) Refresh();
        }
        add.Click+=async (_,_)=>await Edit(null);
        Populate();
        return section;
    }
}
