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

            ActivateBoxSelect();

            var start = ResolveTest();
            string group = CurrentClashDetectiveGroup()
                           ?? (start != null && start.Guid == _lastTestGuid ? _lastGroupName : null);

            _prompt = new SelectionPromptWindow(group);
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

        /// <summary>Switches Navisworks to its rubber-band Select Box tool.</summary>
        public static void ActivateBoxSelect()
        {
            // Supported API first; the internal roamer command is only a fallback.
            try
            {
                var doc = Autodesk.Navisworks.Api.Application.ActiveDocument;
                if (doc != null)
                {
                    doc.Tool.Value = Tool.SelectBox;
                    if (doc.Tool.Value == Tool.SelectBox) return;
                }
            }
            catch (Exception ex)
            {
                Logger.Error("Setting the Select Box tool failed.", ex);
            }
            TryExecuteRoamerCommand("RoamerGUI_MODE_SELECT_BOX");
        }

        // Remembered for the rest of the Navisworks session.
        private static Guid _lastTestGuid;
        private static string _lastGroupName;

        /// <summary>The test currently open in Clash Detective, or Guid.Empty.</summary>
        private static Guid CurrentClashDetectiveTest()
        {
            try
            {
                return Autodesk.Navisworks.Api.Interop.ClashCurrentIssue.CurrentTest is SavedItem t ? t.Guid : Guid.Empty;
            }
            catch (Exception ex)
            {
                Logger.Error("Reading Clash Detective's current test failed.", ex);
                return Guid.Empty;
            }
        }

        /// <summary>The group selected in Clash Detective (or the group of the selected clash), if any.</summary>
        private static string CurrentClashDetectiveGroup()
        {
            try
            {
                return Autodesk.Navisworks.Api.Interop.ClashCurrentIssue.CurrentIssue switch
                {
                    ClashResultGroup g => g.DisplayName,
                    ClashResult r when r.Parent is ClashResultGroup pg => pg.DisplayName,
                    _ => null,
                };
            }
            catch (Exception ex)
            {
                Logger.Error("Reading Clash Detective's current clash failed.", ex);
                return null;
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
        /// The test to group into: the one open in Clash Detective, else the one used
        /// last, else the first test. Read fresh each time so it follows Clash Detective.
        /// </summary>
        public static TestChoice ResolveTest()
        {
            var doc = Autodesk.Navisworks.Api.Application.ActiveDocument;
            if (doc == null) return null;
            var tests = GetTests(doc);
            var current = CurrentClashDetectiveTest();
            var t = tests.FirstOrDefault(x => x.Guid == current)
                    ?? tests.FirstOrDefault(x => x.Guid == _lastTestGuid)
                    ?? tests.FirstOrDefault();
            return t == null ? null : new TestChoice(t.Guid, t.DisplayName);
        }

        /// <summary>Looks up a test by GUID each time; test objects are replaced when tests run.</summary>
        private static ClashTest LiveTest(Document doc, Guid testGuid)
            => GetTests(doc).FirstOrDefault(t => t.Guid == testGuid);

        /// <summary>Names of the groups already in a test, for the group-name dropdown.</summary>
        public static List<string> GroupNames(Guid testGuid)
        {
            var doc = Autodesk.Navisworks.Api.Application.ActiveDocument;
            var test = doc == null ? null : LiveTest(doc, testGuid);
            if (test == null) return new List<string>();
            return test.Children.OfType<ClashResultGroup>()
                .Select(g => g.DisplayName)
                .Distinct()
                .OrderBy(n => n, Comparer<string>.Create(GroupPlanner.NaturalCompare))
                .ToList();
        }

        /// <summary>Clashes in the test that involve any of the items (or anything inside them).</summary>
        public static List<ClashResult> MatchingClashes(Guid testGuid, IEnumerable<ModelItem> items)
        {
            var doc = Autodesk.Navisworks.Api.Application.ActiveDocument;
            var test = doc == null ? null : LiveTest(doc, testGuid);
            var picked = new HashSet<ModelItem>(items);
            var matches = new List<ClashResult>();
            if (test == null || picked.Count == 0) return matches;

            foreach (var r in GroupPlanner.AllResults(test))
                if (TouchesSelection(r.Item1, picked) || TouchesSelection(r.Item2, picked))
                    matches.Add(r);
            return matches;
        }

        /// <summary>
        /// Called by the prompt's Group button. Puts every clash touching the items into
        /// the named group (creating it, or adding to it if it exists). Returns the count.
        /// </summary>
        public static int GroupItems(Guid testGuid, string groupName, IEnumerable<ModelItem> items)
        {
            var doc = Autodesk.Navisworks.Api.Application.ActiveDocument;
            var test = doc == null ? null : LiveTest(doc, testGuid);
            if (test == null) throw new InvalidOperationException("That clash test no longer exists.");

            var matches = MatchingClashes(testGuid, items);
            if (matches.Count == 0) return 0;

            ClashGroupWriter.AddToGroup(doc, test, matches, groupName);
            _lastTestGuid = testGuid;
            _lastGroupName = groupName;
            return matches.Count;
        }

        /// <summary>True if the item is one of the picked items or sits inside one (e.g. a picked pipe run).</summary>
        private static bool TouchesSelection(ModelItem item, HashSet<ModelItem> picked)
        {
            for (var cur = item; cur != null; cur = cur.Parent)
                if (picked.Contains(cur)) return true;
            return false;
        }

        /// <summary>Remembers the test chosen in the prompt even if nothing gets grouped.</summary>
        public static void RememberTest(Guid testGuid) => _lastTestGuid = testGuid;
    }

    /// <summary>A clash test as shown in the prompt: GUID and name only, never a live object.</summary>
    public sealed class TestChoice
    {
        public Guid Guid { get; }
        public string DisplayName { get; }
        public TestChoice(Guid guid, string name) { Guid = guid; DisplayName = name; }
        public override string ToString() => DisplayName;
    }
}
