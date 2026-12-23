using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace NavisworksClashGrouping.Updates;

/// <summary>Shows what's new in the latest release and starts its download.</summary>
public partial class UpdateWindow : Window
{
    private const string Caption = "Check for Updates";
    private readonly UpdateInfo _info;

    private UpdateWindow(UpdateInfo info)
    {
        InitializeComponent();
        HelpPages.OpenOnF1(this, HelpPages.Updates);
        _info = info;
        VersionText.Text = $"Version {UpdateChecker.Show(info.Latest)} is ready to download. You have {UpdateChecker.Show(info.Current)}." +
                           (info.Published is { } date ? $"\nReleased {date:D}." : "");
        NotesText.Text = info.Notes;
    }

    /// <summary>The ribbon button: checks now and offers the update, or says there isn't one.</summary>
    public static void CheckNow()
    {
        UpdateInfo info;
        var old = Mouse.OverrideCursor;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            info = UpdateChecker.Check();
        }
        catch (Exception ex)
        {
            Logger.Error("Update check failed.", ex);
            Mouse.OverrideCursor = old;
            if (MessageBox.Show($"Couldn't check for updates:\n{ex.Message}\n\nYou have version {UpdateChecker.Show(UpdateChecker.CurrentVersion())}. Open the downloads page instead?", Caption,
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                Open(UpdateChecker.ReleasesUrl);
            return;
        }
        finally
        {
            Mouse.OverrideCursor = old;
        }

        if (!info.IsAvailable)
        {
            MessageBox.Show($"You have the latest version ({UpdateChecker.Show(info.Current)}).", Caption,
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var w = new UpdateWindow(info);
        try { new WindowInteropHelper(w).Owner = Autodesk.Navisworks.Api.Application.Gui.MainWindow.Handle; }
        catch { /* runs unowned */ }
        w.ShowDialog();
    }

    private void OnDownload(object sender, RoutedEventArgs e)
    {
        Open(_info.DownloadUrl);
        Close();
    }

    private static void Open(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Logger.Error($"Could not open {url}.", ex);
            MessageBox.Show($"Couldn't open your browser. The download is at:\n{url}", Caption, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
