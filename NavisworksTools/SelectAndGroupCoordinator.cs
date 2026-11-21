using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Interop;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using NavisworksClashGrouping.Grouping;

namespace NavisworksClashGrouping
{
    /// <summary>
    /// Drives the "Select &amp; Group Clashes" ribbon workflow:
    ///   1. Remember the current navigation Tool.
    ///   2. Switch Navisworks into the Select Box rubber-band tool.
    ///   3. Show a small floating prompt so the user can confirm/cancel.
    ///   4. On confirm, intersect CurrentSelection with the chosen ClashTest's
    ///      results and create a new ClashResultGroup containing the matches.
    ///   5. Restore the original Tool.
    /// </summary>
    internal static class SelectAndGroupCoordinator
    {
        private static SelectionPromptWindow? _prompt;
        private static Tool _previousTool;
        private static bool _running;

        public static void Start()
        {
            if (_running)
            {
                _prompt?.Activate();
                return;
            }

            var doc = Autodesk.Navisworks.Api.Application.ActiveDocument;
            if (doc == null)
            {
                MessageBox.Show("No active document.", "Select & Group Clashes",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var tests = GetTests(doc);
            if (tests.Count == 0)
            {
                MessageBox.Show(
                    "No clash tests are defined.\n\n" +
                    "Open Clash Detective, create and run at least one test, then try again.",
                    "Select & Group Clashes",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _running = true;

            // Remember active tool so we can restore it later
            _previousTool = doc.Tool.Value;

            // Start with a clean selection
            try
            {
                doc.CurrentSelection.Clear();
            }
            catch
            {
                /* best effort */
            }

            // Trigger Navisworks' rubber-band "Select Box" command directly.
            // RoamerGUI_MODE_SELECT_BOX is the native command ID for this tool.
            TryExecuteRoamerCommand("RoamerGUI_MODE_SELECT_BOX");

            _prompt = new SelectionPromptWindow(tests);
            SetNavisworksOwner(_prompt);
            _prompt.Closed += (_, _) => Finish();
            _prompt.Show();

            // Give the prompt keyboard focus so the user can type in the
            // group-name TextBox.
            _prompt.Activate();
            _prompt.Focus();
        }

        private static void Finish()
        {
            if (!_running) return;
            _running = false;

            try
            {
                var doc = Autodesk.Navisworks.Api.Application.ActiveDocument;
                if (doc != null)
                    doc.Tool.Value = _previousTool;
            }
            catch (Exception ex)
            {
                Logger.Error("Failed to restore previous tool.", ex);
            }

            _prompt = null;
        }

        private static void SetNavisworksOwner(Window window)
        {
            try
            {
                var handle = Process.GetCurrentProcess().MainWindowHandle;
                if (handle != IntPtr.Zero)
                    new WindowInteropHelper(window).Owner = handle;
            }
            catch (Exception ex)
            {
                Logger.Error("Failed to set Navisworks main window as owner.", ex);
            }
        }

        /// <summary>
        /// Sends a Navisworks RoamerCommands command via the internal
        /// LcRmFrameworkInterface (resolved by reflection so we don't break
        /// when Navisworks ships a renamed type).
        /// </summary>
        private static bool TryExecuteRoamerCommand(string commandId)
        {
            try
            {
                var roamerAsm = AppDomain.CurrentDomain.GetAssemblies()
                    .FirstOrDefault(a => string.Equals(
                        a.GetName().Name, "navisworks.gui.roamer",
                        StringComparison.OrdinalIgnoreCase));

                if (roamerAsm == null)
                {
                    Logger.Info("navisworks.gui.roamer not loaded; skipping " +
                                $"command '{commandId}'.");
                    return false;
                }

                var frameworkType = roamerAsm.GetType(
                    "Autodesk.Navisworks.Gui.Roamer.LcRmFrameworkInterface");
                if (frameworkType == null)
                {
                    Logger.Info("LcRmFrameworkInterface type not found.");
                    return false;
                }

                var instanceProp = frameworkType.GetProperty("Instance",
                    BindingFlags.Public | BindingFlags.Static);
                var instance = instanceProp?.GetValue(null);
                if (instance == null)
                {
                    Logger.Info("LcRmFrameworkInterface.Instance was null.");
                    return false;
                }

                var execMethod = frameworkType.GetMethod(
                    "ExecuteCommand",
                    new[] { typeof(string), typeof(string[]) });
                if (execMethod == null)
                {
                    Logger.Info("ExecuteCommand(string,string[]) not found.");
                    return false;
                }

                execMethod.Invoke(instance,
                    new object[] { commandId, Array.Empty<string>() });

                Logger.Info($"Executed roamer command '{commandId}'.");
                return true;
            }
            catch (Exception ex)
            {
                Logger.Error($"TryExecuteRoamerCommand('{commandId}') failed.", ex);
                return false;
            }
        }

        private static List<ClashTest> GetTests(Document doc)
        {
            try
            {
                return ClashTestTree.AllTests(doc);
            }
            catch (Exception ex)
            {
                Logger.Error("GetTests failed.", ex);
                return new List<ClashTest>();
            }
        }

        /// <summary>
        /// Called by the prompt window when the user clicks "Group".
        /// Returns the number of clash results placed into the new group.
        /// </summary>
        public static int GroupSelectionForTest(ClashTest test, string groupName)
        {
            var doc = Autodesk.Navisworks.Api.Application.ActiveDocument;
            if (doc == null) return 0;

            // Build the set of selected ModelItems (including descendants),
            // because clash results often point to leaf geometry while the user
            // may have picked a parent (e.g. a whole pipe assembly).
            var selected = new HashSet<ModelItem>();
            foreach (var root in doc.CurrentSelection.SelectedItems)
            {
                selected.Add(root);
                foreach (var d in root.DescendantsAndSelf)
                    selected.Add(d);
            }

            if (selected.Count == 0) return 0;

            var matches = new List<ClashResult>();
            CollectMatchingResults(test, selected, matches);

            if (matches.Count == 0) return 0;

            ClashGroupWriter.AddToGroup(doc, test, matches, groupName);
            return matches.Count;
        }

        private static void CollectMatchingResults(SavedItem container,
            HashSet<ModelItem> selectedItems, List<ClashResult> matches)
        {
            if (container is GroupItem g)
            {
                foreach (SavedItem child in g.Children)
                    CollectMatchingResults(child, selectedItems, matches);
                return;
            }

            if (container is ClashResult cr)
            {
                if (TouchesSelection(cr.Item1, selectedItems) ||
                    TouchesSelection(cr.Item2, selectedItems))
                {
                    matches.Add(cr);
                }
            }
        }

        private static bool TouchesSelection(ModelItem? item, HashSet<ModelItem> selectedItems)
        {
            if (item == null) return false;
            if (selectedItems.Contains(item)) return true;

            var parent = item.Parent;
            while (parent != null)
            {
                if (selectedItems.Contains(parent)) return true;
                parent = parent.Parent;
            }

            return false;
        }
    }
}
