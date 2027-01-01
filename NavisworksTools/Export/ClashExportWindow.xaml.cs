using System;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace NavisworksClashGrouping.Export;

/// <summary>
/// "Export Clashes" window: pick clashes from Clash Detective (default tab) or from saved
/// viewpoints (by their name or what they show), filter by status and assignee, and write the XML.
/// One instance at a time; it stays open so several exports can be made in a row.
/// </summary>
public partial class ClashExportWindow : Window
{
    private static ClashExportWindow _open;
    private static string _lastFolder;

    private ClashExportWindow(ClashExportViewModel vm)
    {
        InitializeComponent();
        HelpPages.OpenOnF1(this, HelpPages.ExportClashes);
        System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(this);
        vm.AskSavePath = AskSavePath;
        vm.Owner = this;
        DataContext = vm;
    }

    public static void ShowWindow()
    {
        var doc = Autodesk.Navisworks.Api.Application.ActiveDocument;
        if (doc == null || doc.IsClear)
        {
            MessageBox.Show("Open a model first.", "Export Clashes", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (_open != null)
        {
            _open.Activate();
            return;
        }

        var vm = new ClashExportViewModel(doc);
        if (!vm.Load()) return; // cancelled

        var w = new ClashExportWindow(vm);
        try { new WindowInteropHelper(w).Owner = Autodesk.Navisworks.Api.Application.Gui.MainWindow.Handle; }
        catch { /* runs unowned */ }
        w.Closed += (_, _) => _open = null;
        _open = w;
        w.Show();
    }

    private string AskSavePath(string suggestedName)
    {
        var dlg = new SaveFileDialog
        {
            Title = "Export clashes for Revit",
            Filter = "Clash export (*.xml)|*.xml",
            DefaultExt = ".xml",
            FileName = suggestedName,
            InitialDirectory = _lastFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            OverwritePrompt = true,
        };
        if (dlg.ShowDialog(this) != true) return null;
        _lastFolder = Path.GetDirectoryName(dlg.FileName);
        return dlg.FileName;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
