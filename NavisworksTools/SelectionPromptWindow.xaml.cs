using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Autodesk.Navisworks.Api;

namespace NavisworksClashGrouping
{
    /// <summary>
    /// Floating prompt for Select &amp; Group. Collects elements over several picks,
    /// shows how many clashes they match, and groups them into a new or existing group.
    /// Stays open after grouping so the next group can be made straight away.
    /// </summary>
    public partial class SelectionPromptWindow : Window
    {
        private readonly Document _doc;
        private readonly HashSet<ModelItem> _picked = new();
        private int _pickCount;
        private TestChoice _test;

        public SelectionPromptWindow(string groupName)
        {
            InitializeComponent();
            HelpPages.OpenOnF1(this, HelpPages.SelectAndGroup);

            // Let the WPF window receive keystrokes while Navisworks owns the message loop.
            System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(this);

            RefreshTest();
            CmbGroup.Text = groupName ?? string.Empty;
            UpdateGroupHint();
            Activated += (_, _) => Safe(() => { if (RefreshTest()) UpdateCounts(); });
            CmbGroup.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => UpdateGroupHint()));

            _doc = Autodesk.Navisworks.Api.Application.ActiveDocument;
            if (_doc != null) _doc.CurrentSelection.Changed += CurrentSelection_Changed;

            Loaded += OnLoaded;
            Closed += (_, _) =>
            {
                if (_doc != null) _doc.CurrentSelection.Changed -= CurrentSelection_Changed;
            };
            UpdateCounts();
        }

        private TestChoice SelectedTest => _test;

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            PositionTopRight();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                Activate();
                CmbGroup.Focus();
            }), System.Windows.Threading.DispatcherPriority.ContextIdle);
        }

        private void PositionTopRight()
        {
            try
            {
                var workArea = SystemParameters.WorkArea;
                Left = workArea.Right - Width - 20;
                Top = workArea.Top + 80;
            }
            catch { /* best effort */ }
        }

        // ── Elements ─────────────────────────────────────────────────────

        private IEnumerable<ModelItem> CurrentSelection()
        {
            try { return _doc?.CurrentSelection.SelectedItems.ToList() ?? new List<ModelItem>(); }
            catch { return new List<ModelItem>(); }
        }

        /// <summary>Everything that Group will use: added picks plus whatever is selected now.</summary>
        private List<ModelItem> AllItems() => _picked.Concat(CurrentSelection()).Distinct().ToList();

        private void CurrentSelection_Changed(object sender, EventArgs e) => Safe(() => { RefreshTest(); UpdateCounts(); });

        private void BtnSelectItems_Click(object sender, RoutedEventArgs e)
        {
            SelectAndGroupCoordinator.ActivateBoxSelect();
            ShowStatus("Box-select in the view. Hold Ctrl to add to the selection, then click Add selection or Group.", false);
        }

        private void BtnAddSelection_Click(object sender, RoutedEventArgs e) => Safe(() =>
        {
            var sel = CurrentSelection().ToList();
            if (sel.Count == 0)
            {
                ShowStatus("Nothing is selected in Navisworks yet.", true);
                return;
            }
            int before = _picked.Count;
            foreach (var item in sel) _picked.Add(item);
            _pickCount++;
            _doc.CurrentSelection.Clear(); // ready for the next pick; the picked items are kept here
            ShowStatus($"Added {_picked.Count - before} element(s). Select more, or click Group.", false);
            UpdateCounts();
        });

        private void BtnClear_Click(object sender, RoutedEventArgs e)
        {
            _picked.Clear();
            _pickCount = 0;
            UpdateCounts();
            HideStatus();
        }

        private void UpdateCounts()
        {
            int current = CurrentSelection().Count();
            var test = SelectedTest;
            int clashes = test == null ? 0 : SelectAndGroupCoordinator.MatchingClashes(test.Guid, AllItems()).Count;

            var parts = new List<string>();
            if (_picked.Count > 0) parts.Add($"{_picked.Count} element(s) added in {_pickCount} pick(s)");
            if (current > 0) parts.Add($"{current} selected now");
            string what = parts.Count == 0 ? "Nothing picked yet" : string.Join(" + ", parts);
            TxtPicked.Text = $"{what}  →  {clashes} clash(es) in this test";
            BtnGroup.Content = clashes > 0 ? $"Group {clashes}" : "Group";
        }

        // ── Test and group ───────────────────────────────────────────────

        /// <summary>Follows the test open in Clash Detective. Returns true if it changed.</summary>
        private bool RefreshTest()
        {
            var test = SelectAndGroupCoordinator.ResolveTest();
            bool changed = test?.Guid != _test?.Guid;
            _test = test;
            RunTestName.Text = test?.DisplayName ?? "(no clash tests)";
            if (changed) ReloadGroupNames();
            return changed;
        }

        private void ReloadGroupNames()
        {
            string typed = CmbGroup.Text;
            CmbGroup.Items.Clear();
            if (_test != null)
                foreach (var name in SelectAndGroupCoordinator.GroupNames(_test.Guid)) CmbGroup.Items.Add(name);
            CmbGroup.Text = typed;
            UpdateGroupHint();
        }

        private void UpdateGroupHint()
        {
            string name = CmbGroup.Text?.Trim() ?? string.Empty;
            bool exists = name.Length > 0 && CmbGroup.Items.Cast<object>().Any(i => (string)i == name);
            TxtGroupHint.Text = name.Length == 0
                ? "Leave blank to create a new group named with the time."
                : exists ? "Adds to this existing group." : "Creates a new group.";
        }

        private void BtnGroup_Click(object sender, RoutedEventArgs e)
        {
            try { RefreshTest(); } catch (Exception ex) { Logger.Error("Reading the current test failed.", ex); }
            var test = SelectedTest;
            if (test == null)
            {
                ShowStatus("Open a clash test in Clash Detective first.", true);
                return;
            }

            try
            {
                var items = AllItems();
                if (items.Count == 0)
                {
                    ShowStatus("Select some elements first: box-select in the view, then click Add selection or Group.", true);
                    return;
                }

                string name = CmbGroup.Text?.Trim();
                if (string.IsNullOrEmpty(name)) name = $"Box-Selected {DateTime.Now:HH:mm:ss}";

                int n;
                using (new WaitCursor()) n = SelectAndGroupCoordinator.GroupItems(test.Guid, name, items);
                if (n == 0)
                {
                    ShowStatus($"None of those elements clash in “{test.DisplayName}”.", true);
                    return;
                }

                // Ready for the next group: keep the test and name, forget the elements.
                _picked.Clear();
                _pickCount = 0;
                _doc?.CurrentSelection.Clear();
                ReloadGroupNames();
                CmbGroup.Text = name;
                UpdateCounts();
                ShowStatus($"Put {n} clash(es) in “{name}”. Ctrl+Z undoes it.", false);
            }
            catch (Exception ex)
            {
                Logger.Error("Group from selection failed.", ex);
                ShowStatus($"Couldn't group: {ex.Message}", true);
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

        // ── Helpers ──────────────────────────────────────────────────────

        private void ShowStatus(string text, bool warning)
        {
            TxtStatus.Text = text;
            StatusBox.Background = new SolidColorBrush(warning ? System.Windows.Media.Color.FromRgb(0xFF, 0xF4, 0xE0) : System.Windows.Media.Color.FromRgb(0xE6, 0xF4, 0xFB));
            StatusBox.Visibility = Visibility.Visible;
        }

        private void HideStatus() => StatusBox.Visibility = Visibility.Collapsed;

        /// <summary>Event handlers run inside Navisworks' message loop; never let one throw.</summary>
        private void Safe(Action action)
        {
            try { action(); }
            catch (Exception ex)
            {
                Logger.Error("Select & Group prompt error.", ex);
                try { ShowStatus($"Something went wrong: {ex.Message}", true); } catch { /* window closing */ }
            }
        }

        private sealed class WaitCursor : IDisposable
        {
            private readonly System.Windows.Input.Cursor _old = Mouse.OverrideCursor;
            public WaitCursor() { Mouse.OverrideCursor = Cursors.Wait; }
            public void Dispose() { Mouse.OverrideCursor = _old; }
        }
    }
}
