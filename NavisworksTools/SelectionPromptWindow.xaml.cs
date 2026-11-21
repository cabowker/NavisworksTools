using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;

namespace NavisworksClashGrouping
{
    public partial class SelectionPromptWindow : Window
    {
        private readonly Document? _doc;

        public SelectionPromptWindow(IList<ClashTest> tests)
        {
            InitializeComponent();

            // Hook into the native message pump BEFORE the window is shown
            System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(this);

            foreach (var t in tests)
                CmbTests.Items.Add(t);
            if (CmbTests.Items.Count > 0)
                CmbTests.SelectedIndex = 0;

            _doc = Autodesk.Navisworks.Api.Application.ActiveDocument;
            if (_doc != null)
                _doc.CurrentSelection.Changed += CurrentSelection_Changed;

            Loaded += OnLoaded;
            Closed += (_, _) =>
            {
                if (_doc != null)
                    _doc.CurrentSelection.Changed -= CurrentSelection_Changed;
            };
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            PositionTopRight();

            // Delay the focus until the window has finished rendering
            Dispatcher.BeginInvoke(new Action(() =>
            {
                Activate();
                TxtGroupName.Focus();
                Keyboard.Focus(TxtGroupName);
            }), System.Windows.Threading.DispatcherPriority.ContextIdle);
        }

        private void PositionTopRight()
        {
            try
            {
                var workArea = SystemParameters.WorkArea;
                Left = workArea.Right - Width - 20;
                Top  = workArea.Top + 80;
            }
            catch { /* best effort */ }
        }

        private void CurrentSelection_Changed(object sender, EventArgs e)
        {
            try
            {
                var count = _doc?.CurrentSelection.SelectedItems.Count ?? 0;
                TxtStatus.Text = $"Selection: {count} item(s)";
            }
            catch (Exception ex)
            {
                Logger.Error("CurrentSelection_Changed failed.", ex);
            }
        }

        private void BtnGroup_Click(object sender, RoutedEventArgs e)
        {
            if (CmbTests.SelectedItem is not ClashTest test)
            {
                MessageBox.Show(this, "Please choose a clash test.", "Select & Group Clashes",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                var name = TxtGroupName.Text?.Trim();
                if (string.IsNullOrEmpty(name))
                    name = $"Box-Selected {DateTime.Now:HH:mm:ss}";

                int n = SelectAndGroupCoordinator.GroupSelectionForTest(test, name);

                if (n == 0)
                {
                    MessageBox.Show(this,
                        $"None of the selected model items match any clash results in '{test.DisplayName}'.",
                        "No Matching Clashes",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                MessageBox.Show(this,
                    $"Created group '{name}' with {n} clash(es) in '{test.DisplayName}'.",
                    "Group Created",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                Close();
            }
            catch (Exception ex)
            {
                Logger.Error("Group from box selection failed.", ex);
                MessageBox.Show(this, $"Error: {ex.Message}", "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();
    }
}