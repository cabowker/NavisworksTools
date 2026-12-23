using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace NavisworksClashGrouping.Matrix;

/// <summary>
/// "Clash Matrix" window: pick trades (selection/search sets), tick the pairs to clash,
/// and build or update the Clash Detective tests in one go. One instance at a time.
/// </summary>
public partial class ClashMatrixWindow : Window
{
    private static ClashMatrixWindow _open;
    private static string _lastFolder;

    private ClashMatrixWindow(ClashMatrixViewModel vm)
    {
        InitializeComponent();
        HelpPages.OpenOnF1(this, HelpPages.ClashMatrix);
        System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(this);
        vm.AskFile = AskFile;
        DataContext = vm;
    }

    public static void ShowWindow()
    {
        var doc = Autodesk.Navisworks.Api.Application.ActiveDocument;
        if (doc == null || doc.IsClear)
        {
            MessageBox.Show("Open a model first.", "Clash Matrix", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (_open != null)
        {
            _open.Activate();
            return;
        }

        var w = new ClashMatrixWindow(new ClashMatrixViewModel(doc));
        try { new WindowInteropHelper(w).Owner = Autodesk.Navisworks.Api.Application.Gui.MainWindow.Handle; }
        catch { /* runs unowned */ }
        w.Closed += (_, _) => _open = null;
        _open = w;
        w.Show();
    }

    /// <summary>save = true for Export, false for Import.</summary>
    private string AskFile(bool save, string suggestedName)
    {
        const string filter = "Clash matrix (*.json)|*.json";
        var folder = _lastFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        FileDialog dlg = save
            ? new SaveFileDialog
            {
                Title = "Export clash matrix",
                FileName = Safe(suggestedName) + ".json",
                DefaultExt = ".json",
                OverwritePrompt = true,
            }
            : new OpenFileDialog { Title = "Import clash matrix", CheckFileExists = true };
        dlg.Filter = filter;
        dlg.InitialDirectory = folder;
        if (dlg.ShowDialog(this) != true) return null;
        _lastFolder = Path.GetDirectoryName(dlg.FileName);
        return dlg.FileName;
    }

    private static string Safe(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var s = new string((name ?? "Clash matrix").Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim();
        return s.Length == 0 ? "Clash matrix" : s;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
