using System;
using System.Windows;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using Autodesk.Navisworks.Api.Plugins;

namespace NavisworksClashGrouping
{
    [Plugin("ClashGroupingRibbon", "ValorVDC", DisplayName = "Clash Grouping Tools")]
    [RibbonLayout("ClashGroupingRibbon.xml")]
    [RibbonTab("ID_ClashGroupTab", DisplayName = "BIM Tools")]
    [Command("CMD_SelectAndGroup",
        Icon = "Resources\\mando-32.png",
        LargeIcon = "Resources\\mando-32.png",
        DisplayName = "Select & Group",
        ToolTip = "Box-select model items in the view, then group their clash results")]
    [Command("CMD_GroupClashes",
        Icon = "Resources\\mando-32.png",
        LargeIcon = "Resources\\mando-32.png",
        DisplayName = "Group Clashes",
        ToolTip = "Show or hide the Clash Grouper pane")]
    [Command("CMD_ExportClashes",
        Icon = "Resources\\mando-32.png",
        LargeIcon = "Resources\\mando-32.png",
        DisplayName = "Export Clashes",
        ToolTip = "Export the elements of chosen clashes to XML, for building 3D views in Revit")]
    public class ClashGroupingRibbonPlugin : CommandHandlerPlugin
    {
        /// <summary>Runs when Navisworks loads the plugin: proves the DLL loaded even if the tab doesn't show.</summary>
        public ClashGroupingRibbonPlugin()
        {
            Logger.Info($"Ribbon plugin loaded from {typeof(ClashGroupingRibbonPlugin).Assembly.Location}");
        }

        public override int ExecuteCommand(string commandId, params string[] parameters)
        {
            switch (commandId)
            {
                case "CMD_SelectAndGroup":
                    Logger.Info("CMD_SelectAndGroup invoked.");
                    try
                    {
                        SelectAndGroupCoordinator.Start();
                    }
                    catch (Exception ex)
                    {
                        Logger.Error("Error starting Select & Group workflow.", ex);
                        MessageBox.Show($"Could not start workflow:\n{ex.Message}", "Error",
                            MessageBoxButton.OK, MessageBoxImage.Error);
                    }

                    break;

                case "CMD_GroupClashes":
                    Logger.Info("CMD_GroupClashes invoked.");
                    try
                    {
                        ClashGrouperPane.Toggle();
                    }
                    catch (Exception ex)
                    {
                        Logger.Error("Error opening the Clash Grouper pane.", ex);
                        MessageBox.Show($"Could not open the Clash Grouper pane:\n{ex.Message}", "Error",
                            MessageBoxButton.OK, MessageBoxImage.Error);
                    }

                    break;

                case "CMD_ExportClashes":
                    Logger.Info("CMD_ExportClashes invoked.");
                    try
                    {
                        Export.ClashExportWindow.ShowWindow();
                    }
                    catch (Exception ex)
                    {
                        Logger.Error("Error opening Export Clashes.", ex);
                        MessageBox.Show($"Could not open Export Clashes:\n{ex.Message}", "Error",
                            MessageBoxButton.OK, MessageBoxImage.Error);
                    }

                    break;
            }

            return 0;
        }
    }
}
