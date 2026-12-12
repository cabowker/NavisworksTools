using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows.Data;
using System.Windows.Input;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using NavisworksClashGrouping.Grouping;

namespace NavisworksClashGrouping.Renumber;

/// <summary>A clash test that has groups or single clashes.</summary>
public sealed class RenumberTest : ObservableBase
{
    private bool _isSelected = true;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    public Guid Guid { get; set; }
    public string Name { get; set; }
    public RuleSet Rules { get; set; }
    public string RulesText { get; set; }
    public List<GroupEntry> Groups { get; } = new();

    public int GroupCount => Groups.Count(g => !g.IsSingle);
    public int SingleCount => Groups.Count(g => g.IsSingle && !g.Locked);

    public string Detail => $"{GroupCount} group{(GroupCount == 1 ? "" : "s")}" +
                            (SingleCount > 0 ? $", {SingleCount} single clash{(SingleCount == 1 ? "" : "es")}" : "") +
                            (Rules.NumberGroups ? $", numbered like {GroupPlanner.FormatNumber(Math.Max(0, Rules.NumberStart), Rules).Trim(' ', '-')}" : "");

    private string _warning;
    public string Warning { get => _warning; set => Set(ref _warning, value); }
}

/// <summary>One group or single clash in the preview.</summary>
public sealed class RenumberRow : ObservableBase
{
    public RenumberTest Test { get; set; }
    public GroupEntry Group { get; set; }
    public string TestName => Test.Name;
    public string OldName => Group.Name;

    public bool IsIncluded
    {
        get => !Group.Excluded;
        set
        {
            if (Group.Excluded == !value) return;
            Group.Excluded = !value;
            OnPropertyChanged();
        }
    }

    private string _newName;
    public string NewName { get => _newName; set => Set(ref _newName, value); }

    private string _note;
    public string Note { get => _note; set => Set(ref _note, value); }

    private bool _isChanged;
    public bool IsChanged { get => _isChanged; set => Set(ref _isChanged, value); }
}

public sealed class RenumberGroupsViewModel : ObservableBase
{
    private readonly Document _doc;
    private bool _loading;

    public ObservableCollection<RenumberTest> Tests { get; } = new();
    public ObservableCollection<RenumberRow> Rows { get; } = new();

    /// <summary>The rows on screen: only those that change or were left out, unless all are asked for.</summary>
    public ICollectionView RowsView { get; }

    public ICommand AllTestsCommand { get; }
    public ICommand NoTestsCommand { get; }
    public ICommand IncludeAllCommand { get; }
    public ICommand IncludeNoneCommand { get; }
    public ICommand ApplyCommand { get; }

    public RenumberGroupsViewModel(Document doc)
    {
        _doc = doc;
        RowsView = CollectionViewSource.GetDefaultView(Rows);
        RowsView.Filter = o => o is RenumberRow r && (ShowAll || r.IsChanged || !r.IsIncluded);

        AllTestsCommand = new RelayCommand(() => SetTests(true));
        NoTestsCommand = new RelayCommand(() => SetTests(false));
        IncludeAllCommand = new RelayCommand(() => SetRows(true));
        IncludeNoneCommand = new RelayCommand(() => SetRows(false));
        ApplyCommand = new RelayCommand(Apply, () => ChangeCount > 0);
        Load();
    }

    // ── Choices ──────────────────────────────────────────────────────────

    private bool _renameByRules;
    public bool RenameByRules
    {
        get => _renameByRules;
        set { if (Set(ref _renameByRules, value)) { OnPropertyChanged(nameof(KeepNames)); Safely("Preview", Update); } }
    }
    public bool KeepNames { get => !RenameByRules; set => RenameByRules = !value; }

    private bool _renumberAll;
    public bool RenumberAll
    {
        get => _renumberAll;
        set { if (Set(ref _renumberAll, value)) { OnPropertyChanged(nameof(KeepNumbers)); Safely("Preview", Update); } }
    }
    public bool KeepNumbers { get => !RenumberAll; set => RenumberAll = !value; }

    private bool _includeSingles;
    /// <summary>Also name and number clashes that aren't in a group.</summary>
    public bool IncludeSingles
    {
        get => _includeSingles;
        set { if (Set(ref _includeSingles, value)) Safely("Preview", Rebuild); }
    }

    /// <summary>In the preview: groups, plus single clashes when asked for.</summary>
    private bool IsShown(GroupEntry g) => !g.IsSingle || (IncludeSingles && !g.Locked);

    private bool HasRuleNames(RenumberTest t) => t.Groups.Where(IsShown).All(g => g.RuleNames != null);

    private bool _showAll;
    public bool ShowAll
    {
        get => _showAll;
        set { if (Set(ref _showAll, value)) RowsView.Refresh(); }
    }

    // ── Results ──────────────────────────────────────────────────────────

    private int _changeCount;
    public int ChangeCount
    {
        get => _changeCount;
        private set { if (Set(ref _changeCount, value)) OnPropertyChanged(nameof(ApplyText)); }
    }
    public string ApplyText => ChangeCount == 0 ? "Rename" : $"Rename {ChangeCount}";

    private string _summary;
    public string Summary { get => _summary; private set => Set(ref _summary, value); }

    private string _message;
    public string Message { get => _message; private set => Set(ref _message, value); }

    private bool _messageIsWarning;
    public bool MessageIsWarning { get => _messageIsWarning; private set => Set(ref _messageIsWarning, value); }

    private void Say(string text, bool warning)
    {
        MessageIsWarning = warning;
        Message = text;
    }

    /// <summary>An exception from a window event would take Navisworks down; log and show it instead.</summary>
    private void Safely(string what, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Logger.Error($"Renumber Groups: {what} failed.", ex);
            Say($"{what} failed: {ex.Message}\nDetails are in {Logger.LogFilePath}", true);
        }
    }

    // ── Reading the tests ────────────────────────────────────────────────

    /// <summary>What the Clash Grouper starts with, for models where nothing has been grouped yet.</summary>
    private static RuleSet GrouperDefaults() => new()
    {
        Name = "Location",
        NumberGroups = true,
        Rules =
        {
            new RuleDefinition { Kind = RuleKind.Level },
            new RuleDefinition { Kind = RuleKind.NearestGrid },
            new RuleDefinition { Kind = RuleKind.Proximity, Distance = 2, Unit = LengthUnit.Feet },
        },
    };

    private void Load()
    {
        var unticked = new HashSet<Guid>(Tests.Where(t => !t.IsSelected).Select(t => t.Guid));
        var leftOut = new HashSet<(Guid, int, string)>(Rows.Where(r => !r.IsIncluded).Select(r => (r.Test.Guid, r.Group.Index, r.OldName)));
        var memory = GroupingMemory.Load(_doc);
        memory.TryGetValue(GroupingMemory.DefaultKey, out var modelDefault);

        _loading = true;
        Tests.Clear();
        Rows.Clear();
        foreach (var test in ClashTestTree.AllTests(_doc))
        {
            RuleSet set;
            string source;
            if (memory.TryGetValue(test.Guid, out set)) source = "Its own rules";
            else if ((set = modelDefault) != null) source = "Last rules used in this model";
            else { set = GrouperDefaults(); source = "Clash Grouper defaults"; }

            var t = new RenumberTest
            {
                Guid = test.Guid,
                Name = test.DisplayName,
                Rules = set,
                RulesText = $"{source}: {GroupingMemory.Describe(set)}",
                IsSelected = !unticked.Contains(test.Guid),
            };
            for (int i = 0; i < test.Children.Count; i++)
            {
                var child = test.Children[i];
                var single = child as ClashResult;
                if (single == null && child is not ClashResultGroup) continue;
                var name = child.DisplayName ?? string.Empty;
                t.Groups.Add(new GroupEntry
                {
                    Index = i,
                    Name = name,
                    IsSingle = single != null,
                    // Single clashes follow the statuses ticked in the Clash Grouper, so resolved ones aren't numbered.
                    Locked = single != null && set.Statuses?.Count > 0 &&
                             !set.Statuses.Contains(single.Status.ToString(), StringComparer.OrdinalIgnoreCase),
                    Excluded = leftOut.Contains((test.Guid, i, name)),
                });
            }
            if (t.GroupCount + t.SingleCount == 0) continue;

            t.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(RenumberTest.IsSelected) && !_loading) Safely("Preview", Rebuild);
            };
            Tests.Add(t);
        }
        _loading = false;
        Rebuild();
    }

    private void SetTests(bool on)
    {
        _loading = true;
        foreach (var t in Tests) t.IsSelected = on;
        _loading = false;
        Safely("Preview", Rebuild);
    }

    private void SetRows(bool on)
    {
        _loading = true;
        foreach (var r in RowsView.Cast<RenumberRow>().ToList()) r.IsIncluded = on;
        _loading = false;
        Safely("Preview", Update);
    }

    private void Rebuild()
    {
        // Not inside RowsView.DeferRefresh(): WPF throws when a list changes while its view is deferred.
        Rows.Clear();
        foreach (var t in Tests.Where(t => t.IsSelected))
        foreach (var g in t.Groups.Where(IsShown))
        {
            var row = new RenumberRow { Test = t, Group = g, NewName = g.Name };
            row.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(RenumberRow.IsIncluded) && !_loading) Safely("Preview", Update);
            };
            Rows.Add(row);
        }
        Update();
    }

    // ── Preview ──────────────────────────────────────────────────────────

    private void Update()
    {
        Say(null, false);
        if (RenameByRules) ReadRuleNames();

        var options = new RenumberOptions { RenameByRules = RenameByRules, RenumberAll = RenumberAll, IncludeSingles = IncludeSingles };
        foreach (var test in Tests)
        {
            test.Warning = !test.Rules.NumberGroups
                ? "Its rules have “Number the groups” turned off, so no numbers are added."
                : RenameByRules && test.IsSelected && !HasRuleNames(test)
                    ? "Level and Grid need grids turned on (View › Grids & Levels › Show Grid). Names stay as they are."
                    : null;
        }
        foreach (var rows in Rows.GroupBy(r => r.Test))
        {
            var byGroup = rows.ToDictionary(r => r.Group);
            foreach (var p in GroupRenumberer.Plan(rows.Key.Groups, rows.Key.Rules, options))
            {
                if (!byGroup.TryGetValue(p.Group, out var row)) continue;
                row.NewName = p.NewName;
                row.Note = p.Changed || p.Group.Excluded ? p.Note : "No change";
                row.IsChanged = p.Changed;
            }
        }
        RowsView.Refresh();

        ChangeCount = Rows.Count(r => r.IsChanged);
        int same = Rows.Count(r => !r.IsChanged && r.IsIncluded), left = Rows.Count(r => !r.IsIncluded);
        Summary = Tests.Count == 0
            ? "The clash tests have no results to name. Run them first."
            : Rows.Count == 0
                ? Tests.Any(t => t.IsSelected)
                    ? "No groups in the ticked tests. Tick “Include single clashes” to number clashes that aren't in a group."
                    : "Tick at least one test."
                : $"{ChangeCount} to rename · {same} already fine" + (left > 0 ? $" · {left} left out" : "");
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Asks the rules what each group's clashes, or each single clash, would be called. Kept, as it can be slow.</summary>
    private void ReadRuleNames()
    {
        var todo = Tests.Where(t => t.IsSelected && !HasRuleNames(t)).ToList();
        if (todo.Count == 0) return;
        using (new WaitCursor())
        {
            var ctx = new GroupingContext(_doc);
            var live = ClashTestTree.AllTests(_doc);
            foreach (var t in todo)
            {
                if (ctx.Grid == null && t.Rules.Rules.Any(r => r.Kind is RuleKind.Level or RuleKind.NearestGrid)) continue;
                var test = live.FirstOrDefault(x => x.Guid == t.Guid);
                if (test == null) continue;
                foreach (var g in t.Groups.Where(g => IsShown(g) && g.RuleNames == null))
                {
                    var clashes = test.Children[g.Index] switch
                    {
                        ClashResultGroup group => GroupPlanner.AllResults(group),
                        ClashResult single => new List<ClashResult> { single },
                        _ => new List<ClashResult>(),
                    };
                    g.RuleNames = GroupPlanner.RuleNames(ctx, clashes, t.Rules);
                }
            }
        }
    }

    // ── Apply ────────────────────────────────────────────────────────────

    private void Apply() => Safely("Renaming", () =>
    {
        var requests = Rows.Where(r => r.IsChanged).Select(r => new RenameRequest
        {
            TestGuid = r.Test.Guid, TestName = r.Test.Name, Index = r.Group.Index, OldName = r.OldName, NewName = r.NewName,
        }).ToList();
        int tests = requests.Select(r => r.TestGuid).Distinct().Count();

        RenameResult result;
        using (new WaitCursor()) result = GroupRenamer.Apply(_doc, requests);
        Logger.Info($"Renumber Groups: renamed {result.Renamed} of {requests.Count} groups and single clashes in {tests} tests.");

        Load();
        var text = $"Renamed {result.Renamed} in {tests} test{(tests == 1 ? "" : "s")}. " +
                   "Close this window and press Ctrl+Z to undo it all.";
        if (result.Errors.Count > 0)
            text += $"\n{result.Errors.Count} couldn't be renamed, for example {result.Errors[0]}.\nDetails are in {Logger.LogFilePath}";
        Say(text, result.Errors.Count > 0);
    });

    private sealed class WaitCursor : IDisposable
    {
        private readonly System.Windows.Input.Cursor _old = Mouse.OverrideCursor;
        public WaitCursor() => Mouse.OverrideCursor = Cursors.Wait;
        public void Dispose() => Mouse.OverrideCursor = _old;
    }
}
