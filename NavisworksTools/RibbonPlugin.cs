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
        Icon = "Resources\\SelectAndGroupButton.png",
        LargeIcon = "Resources\\SelectAndGroupButton.png",
        DisplayName = "Select N\nGroup",
        ToolTip = "Box-select model items in the view, then group their clash results")]
    [Command("CMD_GroupClashes",
        Icon = "Resources\\GroupClashesButton.png",
        LargeIcon = "Resources\\GroupClashesButton.png",
        DisplayName = "Group\nClashes",
        ToolTip = "Show or hide the Clash Grouper pane")]
    [Command("CMD_RenumberGroups",
        Icon = "Resources\\RenumberButton.png",
        LargeIcon = "Resources\\RenumberButton.png",
        DisplayName = "Renumber\nGroups",
        ToolTip = "Give clash groups made by hand the Clash Grouper's numbering and names")]
    [Command("CMD_ExportClashes",
        Icon = "Resources\\ExportClashesButton.png",
        LargeIcon = "Resources\\ExportClashesButton.png",
        DisplayName = "Export\nClashes",
        ToolTip = "Export the elements of chosen clashes to XML, for building 3D views in Revit")]
    [Command("CMD_RunAllClashes",
        Icon = "Resources\\RerunAndGroupClashesButton.png",
        LargeIcon = "Resources\\RerunAndGroupClashesButton.png",
        DisplayName = "Clash N\nGroup",
        ToolTip = "Re-run every Clash Detective test and show what changed")]
    [Command("CMD_ClashMatrix",
        Icon = "Resources\\ClashMatrixButton.png",
        LargeIcon = "Resources\\ClashMatrixButton.png",
        DisplayName = "Clash\nMatrix",
        ToolTip = "Build and update clash tests from a trade-by-trade matrix of selection sets")]
    [Command("CMD_CheckForUpdates",
        Icon = "Resources\\UpdateButton.png",
        LargeIcon = "Resources\\UpdateButton.png",
        DisplayName = "Check for\nUpdates",
        ToolTip = "See whether a newer version of BIM Tools is out. You have version " + AppInfo.Version + ".")]
    [Command("CMD_UpdateAvailable",
        Icon = "Resources\\UpdateAvailableButton.png",
        LargeIcon = "Resources\\UpdateAvailableButton.png",
        DisplayName = "Update\nAvailable",
        ToolTip = "A newer version of BIM Tools is out. You have version " + AppInfo.Version + ". Click to see what's new and download it.")]
    public class ClashGroupingRibbonPlugin : CommandHandlerPlugin
    {
        /// <summary>Runs when Navisworks loads the plugin: proves the DLL loaded even if the tab doesn't show.</summary>
        public ClashGroupingRibbonPlugin()
        {
            Logger.Info($"Ribbon plugin loaded from {typeof(ClashGroupingRibbonPlugin).Assembly.Location}");
        }

        /// <summary>"Check for Updates" and "Update Available" share one place on the ribbon: only one shows.</summary>
        public override CommandState CanExecuteCommand(string commandId)
        {
            bool update = Updates.UpdateChecker.Found?.IsAvailable == true;
            return commandId switch
            {
                "CMD_CheckForUpdates" => new CommandState(true) { IsVisible = !update },
                "CMD_UpdateAvailable" => new CommandState(true) { IsVisible = update },
                _ => base.CanExecuteCommand(commandId),
            };
        }

        /// <summary>F1 on one of our ribbon buttons.</summary>
        public override bool TryShowCommandHelp(string commandId)
        {
            var topic = HelpPages.ForCommand(commandId);
            if (topic == null) return base.TryShowCommandHelp(commandId);
            HelpPages.Show(topic);
            return true;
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

                case "CMD_RenumberGroups":
                    Logger.Info("CMD_RenumberGroups invoked.");
                    try
                    {
                        Renumber.RenumberGroupsWindow.ShowWindow();
                    }
                    catch (Exception ex)
                    {
                        Logger.Error("Error opening Renumber Groups.", ex);
                        MessageBox.Show($"Could not open Renumber Groups:\n{ex.Message}", "Error",
                            MessageBoxButton.OK, MessageBoxImage.Error);
                    }

                    break;

                case "CMD_RunAllClashes":
                    Logger.Info("CMD_RunAllClashes invoked.");
                    try
                    {
                        RunAllClashes.Run();
                    }
                    catch (Exception ex)
                    {
                        Logger.Error("Error running all clash tests.", ex);
                        MessageBox.Show($"Could not run the clash tests:\n{ex.Message}", "Error",
                            MessageBoxButton.OK, MessageBoxImage.Error);
                    }

                    break;

                case "CMD_ClashMatrix":
                    Logger.Info("CMD_ClashMatrix invoked.");
                    try
                    {
                        Matrix.ClashMatrixWindow.ShowWindow();
                    }
                    catch (Exception ex)
                    {
                        Logger.Error("Error opening Clash Matrix.", ex);
                        MessageBox.Show($"Could not open Clash Matrix:\n{ex.Message}", "Error",
                            MessageBoxButton.OK, MessageBoxImage.Error);
                    }

                    break;

                case "CMD_CheckForUpdates":
                case "CMD_UpdateAvailable":
                    Logger.Info($"{commandId} invoked.");
                    try
                    {
                        Updates.UpdateWindow.CheckNow();
                    }
                    catch (Exception ex)
                    {
                        Logger.Error("Error checking for updates.", ex);
                        MessageBox.Show($"Could not check for updates:\n{ex.Message}", "Error",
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
