using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Input;
using System.Windows.Threading;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;

namespace NavisworksClashGrouping.Export;

/// <summary>A status the user can show or hide (New, Active, Reviewed, Approved, Resolved).</summary>
public sealed class StatusFilter : ObservableBase
{
    private readonly Action _changed;
    public string Name { get; }
    public int Count { get; set; }
    public string Label => $"{Name} ({Count})";

    private bool _isOn = true;
    public bool IsOn { get => _isOn; set { if (Set(ref _isOn, value)) _changed(); } }

    public StatusFilter(string name, Action changed) { Name = name; _changed = changed; }
}

public sealed class ClashExportViewModel : ObservableBase
{
    public const string Anyone = "Anyone";
    public const string Unassigned = "Unassigned";

    private readonly Document _doc;
    private readonly List<ClashRecord> _records = new();
    private bool _summaryPending;

    public ObservableCollection<ExportNode> ClashRoots { get; } = new();
    public ObservableCollection<ExportNode> ViewpointRoots { get; } = new();
    public ObservableCollection<StatusFilter> Statuses { get; } = new();
    public ObservableCollection<string> Assignees { get; } = new();

    /// <summary>Set by the window: asks where to save. Returns the path, or null.</summary>
    public Func<string, string> AskSavePath { get; set; }

    /// <summary>The window that progress appears over. Null until it is open.</summary>
    public System.Windows.Window Owner { get; set; }

    public ICommand CheckAllCommand { get; }
    public ICommand CheckNoneCommand { get; }
    public ICommand ExpandAllCommand { get; }
    public ICommand CollapseAllCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand ExportCommand { get; }
    public ICommand ShowInFolderCommand { get; }

    public ClashExportViewModel(Document doc)
    {
        _doc = doc;
        CheckAllCommand = new RelayCommand(() => SetAll(true));
        CheckNoneCommand = new RelayCommand(() => SetAll(false));
        ExpandAllCommand = new RelayCommand(() => Expand(true));
        CollapseAllCommand = new RelayCommand(() => Expand(false));
        RefreshCommand = new RelayCommand(() => Load());
        ExportCommand = new RelayCommand(Export, () => TickedCount > 0);
        ShowInFolderCommand = new RelayCommand(ShowInFolder, () => File.Exists(LastExportPath ?? string.Empty));
    }

    // ── Tabs and filters ─────────────────────────────────────────────────

    private int _selectedTab;
    /// <summary>0 = Clash Detective (default), 1 = Viewpoints.</summary>
    public int SelectedTab
    {
        get => _selectedTab;
        set { if (Set(ref _selectedTab, value)) ScheduleSummary(); }
    }

    private IEnumerable<ExportNode> ActiveRoots => SelectedTab == 1 ? ViewpointRoots : ClashRoots;

    private string _assignee = Anyone;
    public string SelectedAssignee
    {
        get => _assignee;
        set { if (Set(ref _assignee, value ?? Anyone)) ApplyFilter(); }
    }

    private string _search = string.Empty;
    public string Search
    {
        get => _search;
        set { if (Set(ref _search, value ?? string.Empty)) ApplyFilter(); }
    }

    private bool Keep(ClashRecord r)
    {
        if (!Statuses.Any(s => s.IsOn && s.Name == r.Status)) return false;

        if (_assignee == Unassigned) { if (!string.IsNullOrEmpty(r.AssignedTo)) return false; }
        else if (_assignee != Anyone && !string.Equals(r.AssignedTo, _assignee, StringComparison.OrdinalIgnoreCase)) return false;

        foreach (var word in _search.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string hay = $"{r.ClashName} {r.TestName} {r.GroupName} {r.AssignedTo} {r.Description}";
            if (hay.IndexOf(word, StringComparison.OrdinalIgnoreCase) < 0) return false;
        }
        return true;
    }

    private bool FiltersAreDefault =>
        Statuses.All(s => s.IsOn) && _assignee == Anyone && _search.Trim().Length == 0;

    private void ApplyFilter()
    {
        bool showUnmatched = FiltersAreDefault; // an unmatched viewpoint has no status or assignee to filter on
        int clashes = ClashRoots.Sum(n => n.ApplyFilter(Keep, showUnmatched));
        ViewpointRoots.Sum(n => n.ApplyFilter(Keep, showUnmatched));
        ShownCount = clashes;
        ScheduleSummary();
    }

    // ── Loading ──────────────────────────────────────────────────────────

    /// <summary>Reads the clashes, showing progress. False when the user cancelled; the list is then unchanged.</summary>
    public bool Load()
    {
        try
        {
            var records = new List<ClashRecord>();
            var clashRoots = new List<ExportNode>();
            var viewpointRoots = new List<ExportNode>();
            var progress = new JobProgress();
            var clock = Stopwatch.StartNew();
            if (!Ui.ProgressWindow.Run(Owner, "Export Clashes", progress,
                    ClashExportReader.ReadClashTree(_doc, clashRoots, records, progress).Cast<object>()
                        .Concat(ClashExportReader.ReadViewpointTree(_doc, viewpointRoots, records, progress).Cast<object>())))
            {
                Logger.Info($"Export Clashes: reading cancelled after {records.Count} clashes, {clock.ElapsedMilliseconds} ms.");
                SetMessage("Refresh cancelled. The list hasn't changed.", true);
                return false;
            }
            Logger.Info($"Export Clashes: read {records.Count} clashes in {progress.Rows.Count} tests, {clock.ElapsedMilliseconds} ms.");

            using (new WaitCursor())
            {
                foreach (var n in ClashRoots.Concat(ViewpointRoots).SelectMany(r => r.SelfAndDescendants()))
                    n.PropertyChanged -= OnNodeChanged;
                _records.Clear();
                _records.AddRange(records);
                ClashRoots.Clear();
                ViewpointRoots.Clear();

                foreach (var n in clashRoots) ClashRoots.Add(n);
                foreach (var n in viewpointRoots) ViewpointRoots.Add(n);
                foreach (var n in ClashRoots.Concat(ViewpointRoots).SelectMany(r => r.SelfAndDescendants()))
                    n.PropertyChanged += OnNodeChanged;

                // Status chips: Clash Detective's order, with how many clashes have each.
                var off = Statuses.Where(s => !s.IsOn).Select(s => s.Name).ToList();
                Statuses.Clear();
                foreach (var name in Enum.GetNames(typeof(ClashResultStatus)))
                    Statuses.Add(new StatusFilter(name, ApplyFilter)
                    {
                        Count = _records.Count(r => r.Status == name),
                    });
                foreach (var s in Statuses) if (off.Contains(s.Name)) s.IsOn = false;

                string keep = _assignee;
                Assignees.Clear();
                Assignees.Add(Anyone);
                Assignees.Add(Unassigned);
                foreach (var a in _records.Select(r => r.AssignedTo).Where(a => !string.IsNullOrEmpty(a))
                             .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(a => a, StringComparer.OrdinalIgnoreCase))
                    Assignees.Add(a);
                _assignee = Assignees.Contains(keep) ? keep : Anyone;
                OnPropertyChanged(nameof(SelectedAssignee));

                int matched = ViewpointRoots.SelectMany(r => r.SelfAndDescendants())
                    .Count(n => n.Kind == ExportNodeKind.Viewpoint && n.IsEnabled);
                int vps = ViewpointRoots.SelectMany(r => r.SelfAndDescendants())
                    .Count(n => n.Kind == ExportNodeKind.Viewpoint);
                ViewpointNote = vps == 0
                    ? "No saved viewpoints in this file."
                    : $"Clashes found for {matched} of {vps} viewpoints. \"Likely\" is the best match in the view. \"Not sure\" ones aren't ticked with their folder: expand them and tick the right clash.";

                ApplyFilter();
                if (_records.Count == 0)
                    SetMessage("No clash results found. Run your tests in Clash Detective, then click Refresh.", true);
                else
                    ClearMessage();
            }
            Logger.Info($"Export Clashes: list ready after {clock.ElapsedMilliseconds} ms.");
        }
        catch (Exception ex)
        {
            Logger.Error("Loading clashes for export failed.", ex);
            SetMessage($"Couldn't read the clashes: {ex.Message}", true);
        }
        return true;
    }

    private string _viewpointNote;
    public string ViewpointNote { get => _viewpointNote; private set => Set(ref _viewpointNote, value); }

    // ── Ticks and counts ─────────────────────────────────────────────────

    private void OnNodeChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ExportNode.IsChecked)) ScheduleSummary();
    }

    private void SetAll(bool value)
    {
        foreach (var r in ActiveRoots.Where(r => r.IsVisible && (!value || !r.IsUnsure))) r.IsChecked = value;
    }

    private void Expand(bool value)
    {
        foreach (var n in ActiveRoots.SelectMany(r => r.SelfAndDescendants()).Where(n => !n.IsLeaf))
            n.IsExpanded = value;
    }

    /// <summary>Counts once per burst of tick changes, not once per row.</summary>
    private void ScheduleSummary()
    {
        if (_summaryPending) return;
        _summaryPending = true;
        Dispatcher.CurrentDispatcher.BeginInvoke(new Action(() =>
        {
            _summaryPending = false;
            var ticked = Ticked();
            TickedCount = ticked.Count;
            int groups = ticked.Where(r => r.GroupName != null).Select(r => r.GroupGuid).Distinct().Count();
            Summary = ticked.Count == 0
                ? $"{ShownCount} clashes shown. Tick the ones to export."
                : $"{ticked.Count} clash(es) ticked" + (groups > 0 ? $" in {groups} group(s)" : string.Empty);
            CommandManager.InvalidateRequerySuggested();
        }), DispatcherPriority.Background);
    }

    private List<ClashRecord> Ticked() =>
        ActiveRoots.SelectMany(r => r.TickedRecords())
            .GroupBy(r => r.ClashGuid).Select(g => g.First()).ToList();

    private int _shownCount;
    public int ShownCount { get => _shownCount; private set => Set(ref _shownCount, value); }

    private int _tickedCount;
    public int TickedCount { get => _tickedCount; private set => Set(ref _tickedCount, value); }

    private string _summary = string.Empty;
    public string Summary { get => _summary; private set => Set(ref _summary, value); }

    // ── Export ───────────────────────────────────────────────────────────

    private string _lastExportPath;
    public string LastExportPath { get => _lastExportPath; private set => Set(ref _lastExportPath, value); }

    private void Export()
    {
        var ticked = Ticked();
        if (ticked.Count == 0) return;

        string title = Path.GetFileNameWithoutExtension(_doc.FileName ?? string.Empty);
        if (string.IsNullOrWhiteSpace(title)) title = "Clashes";
        string path = AskSavePath?.Invoke($"{title} clashes {DateTime.Now:yyyy-MM-dd}.xml");
        if (string.IsNullOrEmpty(path)) return;

        try
        {
            var elements = new HashSet<string>();
            var progress = new JobProgress();
            var clock = Stopwatch.StartNew();
            if (!Ui.ProgressWindow.Run(Owner, "Export Clashes", progress,
                    ClashXmlWriter.Write(_doc, ticked, path, elements, progress)))
            {
                Logger.Info($"Export Clashes: export cancelled after {clock.ElapsedMilliseconds} ms.");
                SetMessage("Export cancelled. No file was written.", true);
                return;
            }
            Logger.Info($"Export Clashes: wrote {ticked.Count} clashes, {clock.ElapsedMilliseconds} ms.");
            LastExportPath = path;
            SetMessage($"Exported {ticked.Count} clash(es) and {elements.Count} element(s) to {Path.GetFileName(path)}.", false);
            CommandManager.InvalidateRequerySuggested();
        }
        catch (Exception ex)
        {
            Logger.Error("Clash export failed.", ex);
            SetMessage($"Couldn't export: {ex.Message}", true);
        }
    }

    private void ShowInFolder()
    {
        try { Process.Start("explorer.exe", $"/select,\"{LastExportPath}\""); }
        catch (Exception ex) { Logger.Error("Opening the export folder failed.", ex); }
    }

    // ── Message ──────────────────────────────────────────────────────────

    private string _message;
    public string Message { get => _message; private set => Set(ref _message, value); }

    private bool _messageIsWarning;
    public bool MessageIsWarning { get => _messageIsWarning; private set => Set(ref _messageIsWarning, value); }

    private void SetMessage(string text, bool warning)
    {
        MessageIsWarning = warning;
        Message = text;
    }

    private void ClearMessage() => Message = null;

    private sealed class WaitCursor : IDisposable
    {
        private readonly System.Windows.Input.Cursor _old = Mouse.OverrideCursor;
        public WaitCursor() { Mouse.OverrideCursor = Cursors.Wait; }
        public void Dispose() { Mouse.OverrideCursor = _old; }
    }
}
