using System.Windows;
using System.Windows.Interop;

namespace NavisworksClashGrouping.Renumber;

/// <summary>
/// "Renumber Groups" window: previews and applies Clash Grouper numbering and names on groups
/// that already exist. Modal, so the tests can't change underneath the preview.
/// </summary>
public partial class RenumberGroupsWindow : Window
{
    private RenumberGroupsWindow(RenumberGroupsViewModel vm)
    {
        InitializeComponent();
        HelpPages.OpenOnF1(this, HelpPages.RenumberGroups);
        DataContext = vm;
    }

    public static void ShowWindow()
    {
        var doc = Autodesk.Navisworks.Api.Application.ActiveDocument;
        if (doc == null || doc.IsClear)
        {
            MessageBox.Show("Open a model first.", "Renumber Groups", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var w = new RenumberGroupsWindow(new RenumberGroupsViewModel(doc));
        try { new WindowInteropHelper(w).Owner = Autodesk.Navisworks.Api.Application.Gui.MainWindow.Handle; }
        catch { /* runs unowned */ }
        w.ShowDialog();
    }
}
