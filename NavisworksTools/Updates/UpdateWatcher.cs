using System;
using Autodesk.Navisworks.Api.Plugins;
using NavisApp = Autodesk.Navisworks.Api.Application;

namespace NavisworksClashGrouping.Updates;

/// <summary>
/// Starts the update check when Navisworks opens. The ribbon plugin can't do it: Navisworks only
/// loads that one when a button is first clicked, while event watchers load straight away.
/// </summary>
[Plugin("NavisworksToolsUpdateWatcher", "ValorVDC", DisplayName = "BIM Tools Update Watcher")]
public class UpdateWatcher : EventWatcherPlugin
{
    private const string RibbonPluginId = "ClashGroupingRibbon.ValorVDC";

    public override void OnLoaded()
    {
        UpdateChecker.StartBackgroundCheck();
        NavisApp.Idle += LoadRibbonPlugin;
    }

    public override void OnUnloading() => NavisApp.Idle -= LoadRibbonPlugin;

    /// <summary>
    /// Until the ribbon plugin is loaded, Navisworks can't ask it which of the two update buttons
    /// to show. Done once, when Navisworks has finished starting.
    /// </summary>
    private static void LoadRibbonPlugin(object sender, EventArgs e)
    {
        NavisApp.Idle -= LoadRibbonPlugin;
        try
        {
            var record = NavisApp.Plugins.FindPlugin(RibbonPluginId);
            if (record == null) Logger.Error($"Update watcher: {RibbonPluginId} not found.");
            else if (!record.IsLoaded) record.LoadPlugin();
        }
        catch (Exception ex)
        {
            // Never let this get in the way of Navisworks starting.
            Logger.Error("Update watcher: could not load the ribbon plugin.", ex);
        }
    }
}
