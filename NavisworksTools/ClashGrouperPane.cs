using System;
using System.Windows.Forms;
using System.Windows.Forms.Integration;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Plugins;
using Application = Autodesk.Navisworks.Api.Application;

namespace NavisworksClashGrouping;

/// <summary>
/// Clash Grouper as a dockable Navisworks pane, so it can sit next to Clash
/// Detective. Toggled by the "Group Clashes" ribbon button.
/// </summary>
[Plugin("ClashGrouperPane", "ValorVDC", DisplayName = "Group Clashes")]
[DockPanePlugin(380, 720, MinimumWidth = 320, MinimumHeight = 300, AutoScroll = false)]
public class ClashGrouperPane : DockPanePlugin
{
    public const string PluginId = "ClashGrouperPane.ValorVDC";

    private ClashGrouperPanelViewModel _vm;
    private Control _host;

    public override Control CreateControlPane()
    {
        _vm = new ClashGrouperPanelViewModel();
        var host = new PaneHost(new ClashGrouperPanel(_vm));
        host.CreateControl();
        _host = host;

        Application.ActiveDocumentChanged += OnActiveDocumentChanged;
        _vm.Attach(Application.ActiveDocument);
        return host;
    }

    public override void DestroyControlPane(Control pane)
    {
        Application.ActiveDocumentChanged -= OnActiveDocumentChanged;
        _vm?.Dispose();
        _vm = null;
        _host = null;
        pane?.Dispose();
    }

    private void OnActiveDocumentChanged(object sender, EventArgs e)
    {
        try { _vm?.Attach(Application.ActiveDocument); }
        catch (Exception ex) { Logger.Error("Switching documents failed.", ex); }
    }

    public override void OnVisibleChanged()
    {
        base.OnVisibleChanged();
        if (_vm != null) _vm.IsVisible = Visible;
    }

    /// <summary>F1 while the pane is active.</summary>
    public override bool TryShowHelp()
    {
        HelpPages.Show(HelpPages.GroupClashes);
        return true;
    }

    /// <summary>F1 at a point on screen: ours only when it is inside the pane, so Navisworks' own help still works elsewhere.</summary>
    public override bool TryShowHelpAtScreenPoint(int x, int y)
    {
        if (!Visible || _host is not { IsHandleCreated: true, Visible: true }) return false;
        if (!_host.RectangleToScreen(_host.ClientRectangle).Contains(x, y)) return false;
        return TryShowHelp();
    }

    /// <summary>
    /// Navisworks doesn't size the control a dock pane returns, so a plain ElementHost
    /// stays at its 200×100 default and the WPF panel is cut off. This host follows
    /// its parent's size instead, including after the pane is docked, floated or resized.
    /// </summary>
    private sealed class PaneHost : UserControl
    {
        private Control _watched;

        public PaneHost(System.Windows.UIElement content)
        {
            Dock = DockStyle.Fill;
            Controls.Add(new ElementHost { Dock = DockStyle.Fill, Child = content });
        }

        protected override void OnParentChanged(EventArgs e)
        {
            base.OnParentChanged(e);
            if (_watched != null) _watched.Resize -= OnParentResize;
            _watched = Parent;
            if (_watched != null) _watched.Resize += OnParentResize;
            FitToParent();
        }

        private void OnParentResize(object sender, EventArgs e) => FitToParent();

        private void FitToParent()
        {
            if (Parent == null) return;
            var area = Parent.ClientSize;
            if (area.Width > 0 && area.Height > 0)
            {
                Location = System.Drawing.Point.Empty;
                Size = area;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _watched != null) _watched.Resize -= OnParentResize;
            base.Dispose(disposing);
        }
    }

    /// <summary>Shows the pane, or hides it if it is already showing.</summary>
    public static void Toggle()
    {
        var record = Application.Plugins.FindPlugin(PluginId);
        if (record == null)
            throw new InvalidOperationException($"Plugin '{PluginId}' is not registered.");
        if (!record.IsLoaded) record.LoadPlugin();
        if (record.LoadedPlugin is DockPanePlugin pane) pane.Visible = !pane.Visible;
    }
}
