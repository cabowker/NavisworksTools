using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using NavisworksClashGrouping.Grouping;

namespace NavisworksClashGrouping;

public partial class PropertyPickerWindow : Window
{
    private readonly List<PropertyChoice> _all;

    private PropertyPickerWindow(List<PropertyChoice> choices)
    {
        InitializeComponent();
        HelpPages.OpenOnF1(this, HelpPages.GroupClashes);
        _all = choices;
        List.ItemsSource = _all;
        SideBox.ItemsSource = RuleChip.PropertySides;
        SideBox.SelectedValue = ItemSide.Item1;
        Loaded += (_, _) => Keyboard.Focus(Search);
    }

    /// <summary>Shows the picker over Navisworks. Returns the chosen property and side, or null.</summary>
    public static Tuple<PropertyChoice, ItemSide> Pick(List<PropertyChoice> choices)
    {
        var w = new PropertyPickerWindow(choices);
        try
        {
            new WindowInteropHelper(w).Owner = Autodesk.Navisworks.Api.Application.Gui.MainWindow.Handle;
        }
        catch { /* runs unowned */ }

        if (w.ShowDialog() != true || w.List.SelectedItem is not PropertyChoice c) return null;
        return Tuple.Create(c, (ItemSide)w.SideBox.SelectedValue);
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        var words = Search.Text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        List.ItemsSource = words.Length == 0
            ? _all
            : _all.Where(c => words.All(w =>
                (c.Display + " " + c.Examples).IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
    }

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Default to the side where the property is most common.
        if (List.SelectedItem is PropertyChoice c) SideBox.SelectedValue = c.BestSide;
    }

    private void List_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (List.SelectedItem != null) DialogResult = true;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem == null)
        {
            MessageBox.Show(this, "Pick a property from the list first.", Title);
            return;
        }
        DialogResult = true;
    }
}
