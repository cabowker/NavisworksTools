using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace NavisworksClashGrouping;

public partial class ClashGrouperPanel : UserControl
{
    private readonly ClashGrouperPanelViewModel _vm;

    public ClashGrouperPanel(ClashGrouperPanelViewModel vm)
    {
        InitializeComponent();
        HelpPages.OpenOnF1(this, HelpPages.GroupClashes);
        _vm = vm;
        DataContext = vm;
        vm.ShowPropertyPicker = choices => PropertyPickerWindow.Pick(choices);
    }

    /// <summary>"+ Then by" opens a menu of everything that can be added.</summary>
    private void ThenBy_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = ThenByButton,
            Placement = PlacementMode.Bottom,
        };
        bool first = true;
        foreach (var option in _vm.AddOptions)
        {
            if (option.StartsGroup && !first) menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem
            {
                Header = option.Label,
                Command = _vm.AddRuleCommand,
                CommandParameter = option,
            });
            first = false;
        }
        menu.IsOpen = true;
    }
}
