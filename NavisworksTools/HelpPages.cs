using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;

namespace NavisworksClashGrouping;

/// <summary>
/// F1 help: opens the help page that ships in the bundle (Contents\Help) in the browser. Each topic
/// is a small file that jumps to its section of index.html.
/// </summary>
internal static class HelpPages
{
    public const string SelectAndGroup = "select-and-group";
    public const string GroupClashes = "group-clashes";
    public const string RenumberGroups = "renumber-groups";
    public const string ClashNGroup = "clash-n-group";
    public const string ClashMatrix = "clash-matrix";
    public const string ExportClashes = "export-clashes";
    public const string Updates = "updates";

    private static readonly Stopwatch SinceShown = new();
    private static string _lastTopic;

    /// <summary>F1 anywhere in the window or panel opens the topic.</summary>
    public static void OpenOnF1(UIElement element, string topic)
        => element.CommandBindings.Add(new CommandBinding(ApplicationCommands.Help, (_, e) =>
        {
            e.Handled = true;
            Show(topic);
        }));

    /// <summary>The topic for a ribbon button, or null if it isn't one of ours.</summary>
    public static string ForCommand(string commandId) => commandId switch
    {
        "CMD_SelectAndGroup" => SelectAndGroup,
        "CMD_GroupClashes" => GroupClashes,
        "CMD_RenumberGroups" => RenumberGroups,
        "CMD_RunAllClashes" => ClashNGroup,
        "CMD_ClashMatrix" => ClashMatrix,
        "CMD_ExportClashes" => ExportClashes,
        "CMD_CheckForUpdates" or "CMD_UpdateAvailable" => Updates,
        _ => null,
    };

    /// <summary>Opens the topic. Never throws: Navisworks calls this from its own message loop.</summary>
    public static void Show(string topic)
    {
        // One F1 can arrive twice in the pane: from WPF and from Navisworks.
        if (topic == _lastTopic && SinceShown.IsRunning && SinceShown.ElapsedMilliseconds < 1000) return;
        _lastTopic = topic;
        SinceShown.Restart();

        string path = null;
        try
        {
            var dllFolder = Path.GetDirectoryName(typeof(HelpPages).Assembly.Location);
            path = Path.GetFullPath(Path.Combine(dllFolder, "..", "Help", topic + ".html"));
            Logger.Info($"Help: {path}");
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Logger.Error("Could not open the help.", ex);
            MessageBox.Show($"Couldn't open the help page:\n{path}\n\n{ex.Message}", "BIM Tools Help",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
