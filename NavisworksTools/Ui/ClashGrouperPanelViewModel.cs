using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using NavisworksClashGrouping.Grouping;

namespace NavisworksClashGrouping;

/// <summary>A one-click way to group (built in, or a preset the user saved).</summary>
public sealed class QuickPick : ObservableBase
{
    private bool _isActive;
    public string Label { get; set; }
    public string Hint { get; set; }
    public string Glyph { get; set; } // Segoe MDL2 Assets
    public RuleSet Preset { get; set; }
    public bool IsCustom { get; set; }
    public bool IsActive { get => _isActive; set => Set(ref _isActive, value); }
}

/// <summary>An entry in the "+ then by" menu.</summary>
public sealed class AddOption
{
    public string Label { get; set; }
    public Func<RuleDefinition> Make { get; set; }
    public bool OpensPicker { get; set; }
    public bool StartsGroup { get; set; } // draw a separator above
}

public sealed class PreviewLine
{
    public string Name { get; set; }
    public int Count { get; set; }

    /// <summary>Blank when only the test's first clashes were read, as the real count isn't known.</summary>
    public string CountText { get; set; }
    public string Test { get; set; }
    public bool IsMore { get; set; }
}

public sealed class StatusToggle : ObservableBase
{
    private bool _isChecked;
    public string Name { get; }
    public bool IsChecked { get => _isChecked; set => Set(ref _isChecked, value); }
    public StatusToggle(string name, bool on) { Name = name; _isChecked = on; }
}

public sealed class ClashGrouperPanelViewModel : ObservableBase, IDisposable
{
    private const int PreviewRows = 10;

    /// <summary>Clashes read per test for the preview. Grouping always reads them all.</summary>
    private const int PreviewClashes = 20;

    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _previewTimer;
    private readonly DispatcherTimer _refreshTimer;
    private Document _doc;
    private DocumentClashTests _dct;
    private GroupingContext _ctx;
    private bool _busy, _previewPending, _modeTouched, _applyingPick;

    public ObservableCollection<ClashTestItem> Tests { get; } = new();
    public ObservableCollection<QuickPick> QuickPicks { get; } = new();
    public ObservableCollection<QuickPick> SavedPicks { get; } = new();
    public ObservableCollection<RuleChip> Chips { get; } = new();
    public ObservableCollection<PreviewLine> Preview { get; } = new();
    public ObservableCollection<StatusToggle> Statuses { get; } = new();
    public IReadOnlyList<AddOption> AddOptions { get; }
    public IReadOnlyList<Option<LengthUnit>> Units => RuleChip.Units;

    /// <summary>Set by the view: shows the property picker and returns the choice, or null.</summary>
    public Func<List<PropertyChoice>, Tuple<PropertyChoice, ItemSide>> ShowPropertyPicker { get; set; }

    public ClashGrouperPanelViewModel()
    {
        _previewTimer = new DispatcherTimer(DispatcherPriority.Background, _ui) { Interval = TimeSpan.FromMilliseconds(450) };
        _previewTimer.Tick += (_, _) => { _previewTimer.Stop(); Safely("Preview", RunPreview); };
        _refreshTimer = new DispatcherTimer(DispatcherPriority.Background, _ui) { Interval = TimeSpan.FromMilliseconds(600) };
        _refreshTimer.Tick += (_, _) => { _refreshTimer.Stop(); if (!_busy) Safely("Refresh", RefreshTests); };

        foreach (var s in new[] { "New", "Active", "Reviewed", "Approved", "Resolved" })
        {
            var t = new StatusToggle(s, s is "New" or "Active" or "Reviewed");
            t.PropertyChanged += (_, _) => SchedulePreview();
            Statuses.Add(t);
        }

        QuickPicks.Add(Pick("Location", "", "Level, then nearest grid, then clashes within 2 ft of each other",
            R(RuleKind.Level), R(RuleKind.NearestGrid),
            new RuleDefinition { Kind = RuleKind.Proximity, Distance = 2, Unit = LengthUnit.Feet }));
        QuickPicks.Add(Pick("Same element", "", "One group per element with the most clashes",
            new RuleDefinition { Kind = RuleKind.SharedElement, Side = ItemSide.Either }));
        QuickPicks.Add(Pick("Trade / system", "", "Item 1 system, then what it hits",
            Prop(ItemSide.Item1, "Element", "System Name"), Prop(ItemSide.Item2, "Element", "Category")));
        QuickPicks.Add(Pick("Room", "", "Revit room or space the clash is in",
            R(RuleKind.Room)));

        AddOptions = new List<AddOption>
        {
            new() { Label = "Level", Make = () => R(RuleKind.Level) },
            new() { Label = "Grid", Make = () => R(RuleKind.NearestGrid) },
            new() { Label = "Room", Make = () => R(RuleKind.Room) },
            new() { Label = "Nearby clashes (within 2 ft)", Make = () => new RuleDefinition { Kind = RuleKind.Proximity, Distance = 2, Unit = LengthUnit.Feet } },
            new() { Label = "Zone (10 ft cells)", Make = () => new RuleDefinition { Kind = RuleKind.Zone, Distance = 10, Unit = LengthUnit.Feet } },
            new() { Label = "Same element", StartsGroup = true, Make = () => new RuleDefinition { Kind = RuleKind.SharedElement, Side = ItemSide.Either } },
            new() { Label = "Model pair (source files)", Make = () => R(RuleKind.ModelPair) },
            new() { Label = "Item 1 category", StartsGroup = true, Make = () => Prop(ItemSide.Item1, "Element", "Category") },
            new() { Label = "Item 2 category", Make = () => Prop(ItemSide.Item2, "Element", "Category") },
            new() { Label = "Item 1 type", Make = () => Prop(ItemSide.Item1, "Element", "Type") },
            new() { Label = "Item 2 type", Make = () => Prop(ItemSide.Item2, "Element", "Type") },
            new() { Label = "Item 1 system", Make = () => Prop(ItemSide.Item1, "Element", "System Name") },
            new() { Label = "Item 2 system", Make = () => Prop(ItemSide.Item2, "Element", "System Name") },
            new() { Label = "Other property…", StartsGroup = true, OpensPicker = true },
        };

        foreach (var s in RuleSetStore.Load()) SavedPicks.Add(FromPreset(s));

        Chips.CollectionChanged += OnChipsChanged;

        SelectAllCommand = new RelayCommand(() => SetAllTests(true));
        SelectNoneCommand = new RelayCommand(() => SetAllTests(false));
        RefreshCommand = new RelayCommand(() => { _ctx = null; RefreshTests(); });
        ApplyPickCommand = new RelayCommand<QuickPick>(ApplyPick);
        AddRuleCommand = new RelayCommand<AddOption>(AddRule);
        SelectChipCommand = new RelayCommand<RuleChip>(c => SelectedChip = SelectedChip == c ? null : c);
        RemoveChipCommand = new RelayCommand<RuleChip>(c => Chips.Remove(c));
        MoveChipLeftCommand = new RelayCommand<RuleChip>(c => MoveChip(c, -1));
        MoveChipRightCommand = new RelayCommand<RuleChip>(c => MoveChip(c, +1));
        ChangePropertyCommand = new RelayCommand<RuleChip>(ChangeProperty);
        GroupCommand = new RelayCommand(OnGroup, () => CanApply && !_busy);
        UngroupCommand = new RelayCommand(OnUngroup, () => Tests.Any(t => t.IsSelected));
        ForgetCommand = new RelayCommand(OnForget, () => Tests.Any(t => t.IsSelected && t.HasMemory));
        SavePresetCommand = new RelayCommand(OnSavePreset);
        DeletePresetCommand = new RelayCommand<QuickPick>(OnDeletePreset);
        ToggleMoreCommand = new RelayCommand(() => ShowMore = !ShowMore);
        RunTestCommand = new RelayCommand<ClashTestItem>(OnRunTest, _ => !_busy);
        PreviewAllCommand = new RelayCommand(() => { _previewAll = true; SchedulePreview(); }, () => !_busy);

        ApplyPick(QuickPicks[0]);
    }

    private static RuleDefinition R(RuleKind k) => new() { Kind = k };
    private static RuleDefinition Prop(ItemSide side, string cat, string prop)
        => new() { Kind = RuleKind.Property, Side = side, Category = cat, PropertyName = prop };

    private static QuickPick Pick(string label, string glyph, string hint, params RuleDefinition[] rules)
        => new() { Label = label, Glyph = glyph, Hint = hint, Preset = new RuleSet { Name = label, Rules = rules.ToList() } };

    private static QuickPick FromPreset(RuleSet s) => new()
    {
        Label = s.Name, Glyph = "", IsCustom = true, Preset = s,
        Hint = string.Join(" › ", s.Rules.Select(r => new RuleChip(r).Label)),
    };

    // ── Document binding ─────────────────────────────────────────────────

    /// <summary>Points the panel at a document (or none). Called on load and when the active document changes.</summary>
    public void Attach(Document doc)
    {
        Detach();
        _doc = doc;
        try
        {
            _dct = doc?.GetClash()?.TestsData;
            if (_dct != null) _dct.Changed += OnTestsChanged;
            if (doc != null) doc.Models.CollectionChanged += OnModelsChanged;
        }
        catch (Exception ex)
        {
            Logger.Error("Could not read clash data.", ex);
        }
        Safely("Refresh", RefreshTests);
    }

    private void Detach()
    {
        try
        {
            if (_dct != null) _dct.Changed -= OnTestsChanged;
            if (_doc != null) _doc.Models.CollectionChanged -= OnModelsChanged;
        }
        catch (Exception ex)
        {
            Logger.Error("Detaching from the document failed.", ex);
        }
        _dct = null;
        _doc = null;
        _ctx = null;
    }

    private void OnTestsChanged(object sender, EventArgs e)
    {
        // Run, Update All, edits and our own writes all replace test and result objects,
        // which disposes the model items the context has cached. Drop it and refresh later.
        _ctx = null;
        if (!_isVisible) { _stale = true; return; }
        if (_busy) return;
        _refreshTimer.Stop();
        _refreshTimer.Start();
    }

    private void OnModelsChanged(object sender, EventArgs e) => OnTestsChanged(sender, e);

    /// <summary>The live test for a row, looked up by GUID; null if it was deleted.</summary>
    private ClashTest Live(ClashTestItem item)
        => _doc == null ? null : ClashTestTree.AllTests(_doc).FirstOrDefault(t => t.Guid == item.TestGuid);

    /// <summary>Ticked rows paired with their live tests (rows whose test is gone are skipped).</summary>
    private List<(ClashTestItem Item, ClashTest Test)> LiveSelected()
    {
        if (_doc == null) return new List<(ClashTestItem, ClashTest)>();
        var byGuid = new Dictionary<Guid, ClashTest>();
        foreach (var t in ClashTestTree.AllTests(_doc))
            if (!byGuid.ContainsKey(t.Guid)) byGuid[t.Guid] = t;
        return SelectedTests
            .Where(i => byGuid.ContainsKey(i.TestGuid))
            .Select(i => (i, byGuid[i.TestGuid]))
            .ToList();
    }

    /// <summary>
    /// Timer and event callbacks run outside any try/catch of Navisworks', so an
    /// exception there takes the whole application down. Log it and show it instead.
    /// </summary>
    private void Safely(string what, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Logger.Error($"{what} failed.", ex);
            _ctx = null;
            try { SetMessage($"{what} failed: {ex.Message}. Click the refresh icon to reload.", true); }
            catch { /* the panel itself is gone */ }
        }
    }

    private void RefreshTests()
    {
        var wasSelected = new HashSet<Guid>(Tests.Where(t => t.IsSelected).Select(t => t.TestGuid));
        bool first = Tests.Count == 0;
        foreach (var t in Tests) t.PropertyChanged -= OnTestPropertyChanged;
        Tests.Clear();

        if (_doc != null)
        {
            List<ClashTest> all;
            try { all = ClashTestTree.AllTests(_doc); }
            catch (Exception ex) { Logger.Error("Listing clash tests failed.", ex); all = new List<ClashTest>(); }

            foreach (var test in all)
            {
                var item = new ClashTestItem(test);
                item.IsSelected = first ? item.UngroupedCount > 0 : wasSelected.Contains(test.Guid);
                item.PropertyChanged += OnTestPropertyChanged;
                Tests.Add(item);
            }
            // Nothing loose anywhere: pre-select the first test that has results so the preview shows something.
            if (first && Tests.All(t => !t.IsSelected))
            {
                var any = Tests.FirstOrDefault(t => t.TotalCount > 0);
                if (any != null) any.IsSelected = true;
            }
        }

        _memory = GroupingMemory.Load(_doc);
        foreach (var t in Tests)
            t.SetMemory(_memory.TryGetValue(t.TestGuid, out var m) ? GroupingMemory.Describe(m) : "");
        if (first) LoadMemoryIfSingle();

        OnPropertyChanged(nameof(HasTests));
        OnPropertyChanged(nameof(NoTestsText));
        UpdateBanner();
        SchedulePreview();
    }

    // ── Remembered grouping per test ─────────────────────────────────────

    private Dictionary<Guid, RuleSet> _memory = new();

    private bool _rememberRules = true;
    /// <summary>When grouping, store the rules in the model for each ticked test.</summary>
    public bool RememberRules { get => _rememberRules; set => Set(ref _rememberRules, value); }

    /// <summary>When exactly one test is ticked and it has remembered rules, load them.</summary>
    private void LoadMemoryIfSingle()
    {
        var ticked = SelectedTests.ToList();
        if (ticked.Count != 1 || !_memory.TryGetValue(ticked[0].TestGuid, out var set)) return;
        ApplyPick(new QuickPick { Label = set.Name, Preset = set, IsCustom = true });
        foreach (var p in QuickPicks.Concat(SavedPicks)) p.IsActive = false;
        SetMessage($"Loaded the rules remembered for “{ticked[0].DisplayName}”: {GroupingMemory.Describe(set)}.", false);
    }

    private void RememberFor(IEnumerable<(ClashTestItem Item, ClashTest Test)> tests, RuleSet set)
    {
        foreach (var (item, test) in tests)
        {
            GroupingMemory.Remember(_doc, test.Guid, test.DisplayName, set);
            _memory[test.Guid] = set;
            item.SetMemory(GroupingMemory.Describe(set));
        }
        // The latest rules also become the default for tests that have none of their own.
        GroupingMemory.Remember(_doc, GroupingMemory.DefaultKey, GroupingMemory.DefaultName, set);
        _memory[GroupingMemory.DefaultKey] = set;
    }

    private void OnForget()
    {
        int n = 0;
        try
        {
            foreach (var item in SelectedTests.Where(t => t.HasMemory).ToList())
            {
                GroupingMemory.Forget(_doc, item.TestGuid);
                _memory.Remove(item.TestGuid);
                item.SetMemory("");
                n++;
            }
            SetMessage($"Forgot the remembered rules for {n} test(s). Save the model to keep the change.", false);
        }
        catch (Exception ex)
        {
            Logger.Error("Forgetting remembered grouping failed.", ex);
            SetMessage($"Couldn't forget the rules: {ex.Message}", true);
        }
    }

    private void OnTestPropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ClashTestItem.IsSelected)) return;
        if (!_busy && sender is ClashTestItem { IsSelected: true }) LoadMemoryIfSingle();
        UpdateBanner();
        SchedulePreview();
    }

    public bool HasTests => Tests.Count > 0;
    public string NoTestsText => _doc == null
        ? "Open a model to start."
        : "No clash tests yet. Create and run one in Clash Detective.";

    private IEnumerable<ClashTestItem> SelectedTests => Tests.Where(t => t.IsSelected);

    private void SetAllTests(bool on)
    {
        foreach (var t in Tests) t.IsSelected = on;
    }

    // ── Existing groups ──────────────────────────────────────────────────

    private bool _startOver;
    /// <summary>True = explode existing groups and regroup; false = add to them.</summary>
    public bool StartOver
    {
        get => _startOver;
        set
        {
            if (!Set(ref _startOver, value)) return;
            OnPropertyChanged(nameof(AddToExisting));
            _modeTouched = true;
            SchedulePreview();
        }
    }

    public bool AddToExisting { get => !_startOver; set => StartOver = !value; }

    private bool _showBanner;
    public bool ShowBanner { get => _showBanner; private set => Set(ref _showBanner, value); }

    private string _bannerText = string.Empty;
    public string BannerText { get => _bannerText; private set => Set(ref _bannerText, value); }

    private void UpdateBanner()
    {
        var sel = SelectedTests.ToList();
        var grouped = sel.Where(t => t.GroupCount > 0).ToList();
        ShowBanner = grouped.Count > 0;
        if (!ShowBanner) return;

        int loose = sel.Sum(t => t.UngroupedCount);
        BannerText = grouped.Count == 1 && sel.Count == 1
            ? $"This test already has {grouped[0].GroupCount} groups and {loose} loose clashes."
            : $"{grouped.Count} of the selected tests already have groups ({loose} loose clashes).";

        // Until the user chooses, pick the option that will actually do something.
        if (!_modeTouched)
        {
            _startOver = loose == 0;
            OnPropertyChanged(nameof(StartOver));
            OnPropertyChanged(nameof(AddToExisting));
        }
    }

    // ── Rules (quick picks and chips) ────────────────────────────────────

    private RuleChip _selectedChip;
    public RuleChip SelectedChip
    {
        get => _selectedChip;
        set
        {
            if (_selectedChip != null) _selectedChip.IsSelected = false;
            if (value != null && !value.HasSettings) value = null; // nothing to edit
            Set(ref _selectedChip, value);
            if (value != null) value.IsSelected = true;
        }
    }

    public bool HasChips => Chips.Count > 0;

    private void ApplyPick(QuickPick pick)
    {
        _applyingPick = true;
        try
        {
            SelectedChip = null;
            Chips.Clear();
            foreach (var r in pick.Preset.Rules) Chips.Add(NewChip(r));
            if (pick.IsCustom)
            {
                MinGroupSize = pick.Preset.MinGroupSize;
                GroupLeftovers = !pick.Preset.KeepLeftoversLoose;
                LeftoverName = pick.Preset.LeftoverName;
                Prefix = pick.Preset.Prefix;
                NumberGroups = pick.Preset.NumberGroups;
                NumberStart = pick.Preset.NumberStart;
                NumberDigits = pick.Preset.NumberDigits;
                foreach (var s in Statuses)
                    s.IsChecked = pick.Preset.Statuses.Contains(s.Name, StringComparer.OrdinalIgnoreCase);
                PresetName = pick.Preset.Name;
            }
            foreach (var p in QuickPicks.Concat(SavedPicks)) p.IsActive = ReferenceEquals(p, pick);
        }
        finally
        {
            _applyingPick = false;
        }
        SchedulePreview();
    }

    private RuleChip NewChip(RuleDefinition d)
    {
        var chip = new RuleChip(d);
        chip.Edited += () => { ClearActivePick(); SchedulePreview(); };
        return chip;
    }

    private void OnChipsChanged(object sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(HasChips));
        if (!_applyingPick)
        {
            ClearActivePick();
            if (SelectedChip != null && !Chips.Contains(SelectedChip)) SelectedChip = null;
            SchedulePreview();
        }
    }

    private void ClearActivePick()
    {
        if (_applyingPick) return;
        foreach (var p in QuickPicks.Concat(SavedPicks)) p.IsActive = false;
    }

    private void AddRule(AddOption option)
    {
        if (option.OpensPicker)
        {
            var picked = PickProperty();
            if (picked == null) return;
            var chip = NewChip(Prop(picked.Item2, picked.Item1.Category, picked.Item1.Property));
            Chips.Add(chip);
            return;
        }
        var added = NewChip(option.Make());
        Chips.Add(added);
        if (added.HasSettings && added.Kind is RuleKind.Proximity or RuleKind.Zone) SelectedChip = added;
    }

    private void ChangeProperty(RuleChip chip)
    {
        var picked = PickProperty();
        if (picked == null) return;
        chip.Category = picked.Item1.Category;
        chip.PropertyName = picked.Item1.Property;
        chip.Side = picked.Item2;
    }

    private Tuple<PropertyChoice, ItemSide> PickProperty()
    {
        if (_doc == null || ShowPropertyPicker == null) return null;
        var tests = LiveSelected().Select(p => p.Test).ToList();
        if (tests.Count == 0) tests = ClashTestTree.AllTests(_doc);
        List<PropertyChoice> choices;
        using (new WaitCursor())
        {
            choices = PropertyCatalog.Scan(Context(), tests);
        }
        if (choices.Count == 0)
        {
            SetMessage("No groupable properties found on the clashing elements. Run the test first.", true);
            return null;
        }
        return ShowPropertyPicker(choices);
    }

    private void MoveChip(RuleChip c, int delta)
    {
        int i = Chips.IndexOf(c), j = i + delta;
        if (i < 0 || j < 0 || j >= Chips.Count) return;
        Chips.Move(i, j);
    }

    // ── More options ─────────────────────────────────────────────────────

    private bool _showMore;
    public bool ShowMore { get => _showMore; set => Set(ref _showMore, value); }

    private int _minGroupSize = 2;
    public int MinGroupSize
    {
        get => _minGroupSize;
        set { if (Set(ref _minGroupSize, Math.Max(1, value))) SchedulePreview(); }
    }

    private bool _groupLeftovers = true;
    /// <summary>Put clashes too few for a group of their own into one leftovers group.</summary>
    public bool GroupLeftovers
    {
        get => _groupLeftovers;
        set { if (Set(ref _groupLeftovers, value)) SchedulePreview(); }
    }

    private string _leftoverName = RuleSet.DefaultLeftoverName;
    public string LeftoverName
    {
        get => _leftoverName;
        set
        {
            if (Set(ref _leftoverName, string.IsNullOrWhiteSpace(value) ? RuleSet.DefaultLeftoverName : value.Trim()))
                SchedulePreview();
        }
    }

    private string _prefix = string.Empty;
    public string Prefix
    {
        get => _prefix;
        set { if (Set(ref _prefix, value ?? string.Empty)) SchedulePreview(); }
    }

    private bool _numberGroups = true;
    /// <summary>Put a running number in front of each new group ("001 - …").</summary>
    public bool NumberGroups
    {
        get => _numberGroups;
        set { if (Set(ref _numberGroups, value)) NumberingChanged(); }
    }

    private int _numberStart = 1;
    public int NumberStart
    {
        get => _numberStart;
        set { if (Set(ref _numberStart, Math.Max(1, value))) NumberingChanged(); }
    }

    private int _numberDigits = 3;
    public int NumberDigits
    {
        get => _numberDigits;
        set { if (Set(ref _numberDigits, Math.Min(6, Math.Max(1, value)))) NumberingChanged(); }
    }

    /// <summary>What the first new group will look like, e.g. "001 - Level 1 | E-8".</summary>
    public string NumberExample => GroupPlanner.FormatNumber(NumberStart, CurrentRuleSet()) + "Level 1 | E-8";

    private void NumberingChanged()
    {
        OnPropertyChanged(nameof(NumberExample));
        SchedulePreview();
    }

    private string _presetName = string.Empty;
    public string PresetName { get => _presetName; set => Set(ref _presetName, value ?? string.Empty); }

    private RuleSet CurrentRuleSet() => new()
    {
        Name = string.IsNullOrWhiteSpace(PresetName) ? "My preset" : PresetName.Trim(),
        Rules = Chips.Select(c => c.ToDefinition()).ToList(),
        MinGroupSize = MinGroupSize,
        KeepLeftoversLoose = !GroupLeftovers,
        LeftoverName = LeftoverName,
        Mode = StartOver ? RegroupMode.RegroupAll : RegroupMode.UngroupedOnly,
        Statuses = Statuses.Where(s => s.IsChecked).Select(s => s.Name).ToList(),
        Prefix = Prefix,
        NumberGroups = NumberGroups,
        NumberStart = NumberStart,
        NumberDigits = NumberDigits,
    };

    private void OnSavePreset()
    {
        if (Chips.Count == 0) { SetMessage("Pick at least one rule before saving a preset.", true); return; }
        var set = CurrentRuleSet();
        var existing = SavedPicks.FirstOrDefault(p => string.Equals(p.Label, set.Name, StringComparison.OrdinalIgnoreCase));
        var pick = FromPreset(set);
        if (existing != null) SavedPicks[SavedPicks.IndexOf(existing)] = pick;
        else SavedPicks.Add(pick);
        foreach (var p in QuickPicks.Concat(SavedPicks)) p.IsActive = ReferenceEquals(p, pick);
        PersistPresets($"Saved preset “{set.Name}”.");
    }

    private void OnDeletePreset(QuickPick pick)
    {
        if (!pick.IsCustom) return;
        if (MessageBox.Show($"Delete the preset “{pick.Label}”?", "Clash Grouper",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        SavedPicks.Remove(pick);
        PersistPresets($"Deleted preset “{pick.Label}”.");
    }

    private void PersistPresets(string done)
    {
        try
        {
            RuleSetStore.Save(SavedPicks.Select(p => p.Preset));
            SetMessage(done, false);
        }
        catch (Exception ex)
        {
            Logger.Error("Saving presets failed.", ex);
            SetMessage($"Couldn't save presets: {ex.Message}", true);
        }
    }

    // ── Preview ──────────────────────────────────────────────────────────

    private string _summary = string.Empty;
    public string Summary { get => _summary; private set => Set(ref _summary, value); }

    private string _groupButtonText = "Group clashes";
    public string GroupButtonText { get => _groupButtonText; private set => Set(ref _groupButtonText, value); }

    private bool _canApply;
    public bool CanApply { get => _canApply; private set => Set(ref _canApply, value); }

    private bool _isPreviewing;
    public bool IsPreviewing { get => _isPreviewing; private set => Set(ref _isPreviewing, value); }

    /// <summary>Set by "Preview all clashes"; lasts for one preview.</summary>
    private bool _previewAll;

    private bool _isSample;
    /// <summary>The preview read only the first clashes of a test.</summary>
    public bool IsSample { get => _isSample; private set => Set(ref _isSample, value); }

    public string SampleNote => $"Examples from the first {PreviewClashes} clashes of each test. Grouping includes them all.";

    public bool ShowTestColumn => SelectedTests.Count() > 1;

    private string _message = string.Empty;
    public string Message { get => _message; private set { if (Set(ref _message, value)) OnPropertyChanged(nameof(HasMessage)); } }
    public bool HasMessage => !string.IsNullOrEmpty(_message);

    private bool _messageIsWarning;
    public bool MessageIsWarning { get => _messageIsWarning; private set => Set(ref _messageIsWarning, value); }

    private void SetMessage(string text, bool warning)
    {
        MessageIsWarning = warning;
        Message = text ?? string.Empty;
    }

    private GroupingContext Context()
    {
        if (_ctx == null || !ReferenceEquals(_ctx.Document, _doc)) _ctx = new GroupingContext(_doc);
        return _ctx;
    }

    public void SchedulePreview()
    {
        if (!_isVisible) { _stale = true; return; }
        _previewTimer.Stop();
        _previewTimer.Start();
    }

    private async void RunPreview()
    {
        if (_busy) { _previewPending = true; return; }

        bool all = _previewAll;
        _previewAll = false;
        Preview.Clear();
        IsSample = false;
        CanApply = false;
        GroupButtonText = "Group clashes";
        Summary = string.Empty;
        OnPropertyChanged(nameof(ShowTestColumn));

        var tests = SelectedTests.ToList();
        if (_doc == null || Tests.Count == 0) { SetMessage(NoTestsText, false); return; }
        if (tests.Count == 0) { SetMessage("Tick a clash test to see what will be grouped.", false); return; }
        if (Chips.Count == 0) { SetMessage("Pick a way to group, or add a rule with “+ Then by”.", false); return; }

        var set = CurrentRuleSet();
        if (set.Statuses.Count == 0) { SetMessage("Tick at least one status under More options.", true); return; }
        var badProp = Chips.FirstOrDefault(c => c.Kind == RuleKind.Property &&
            (string.IsNullOrWhiteSpace(c.Category) || string.IsNullOrWhiteSpace(c.PropertyName)));
        if (badProp != null) { SetMessage("Choose a property for the highlighted rule.", true); SelectedChip = badProp; return; }

        _busy = true;
        IsPreviewing = true;
        try
        {
            await _ui.InvokeAsync(() => { }, DispatcherPriority.Background); // let the spinner paint
            var ctx = Context();
            var plans = new List<GroupingPlan>();
            if (!all)
                plans.AddRange(LiveSelected().Select(p => GroupPlanner.Plan(ctx, p.Test, set, PreviewClashes)));
            else
            {
                var progress = new JobProgress();
                if (!Ui.ProgressWindow.Run(null, "Preview All Clashes", progress, PreviewAllSteps(ctx, set, plans, progress), HelpPages.GroupClashes))
                {
                    _previewPending = true; // cancelled: back to the quick preview
                    return;
                }
            }
            bool sample = plans.Any(p => p.IsSample);

            var lines = plans.SelectMany(p => p.Groups.Select(g => new PreviewLine
            {
                Name = g.Name + (g.MergesExisting ? "  (existing)" : ""),
                Count = g.Count,
                CountText = p.IsSample ? string.Empty : g.Count.ToString(),
                Test = p.Test.DisplayName,
            })).OrderByDescending(l => l.Count).ToList();

            foreach (var l in lines.Take(PreviewRows)) Preview.Add(l);
            if (lines.Count > PreviewRows)
                Preview.Add(new PreviewLine { Name = sample ? "+ more groups" : $"+ {lines.Count - PreviewRows} more groups", IsMore = true });

            int grouped = plans.Sum(p => p.Grouped);
            int groups = plans.Sum(p => p.Groups.Count);
            int loose = plans.Sum(p => p.BelowMinimum);
            int leftover = plans.Sum(p => p.Leftovers);
            CanApply = grouped > 0;
            IsSample = sample;
            GroupButtonText = grouped > 0 && !sample ? $"Group {grouped} clashes" : "Group clashes";
            Summary = sample ? "examples"
                : grouped > 0
                ? $"{groups} groups"
                  + (leftover > 0 ? $" · {leftover} odd clashes go in “{LeftoverName}”" : "")
                  + (loose > 0 ? $" · {loose} single clashes stay loose" : "")
                : string.Empty;

            if (_sticky != null) { SetMessage(_sticky, _stickyWarn); _sticky = null; }
            else if (grouped == 0) SetMessage(WhyNothing(tests, plans, set), true);
            else if (NeedsGridButMissing()) SetMessage("Level and Grid need grids turned on: View › Grids & Levels › Show Grid.", true);
            else SetMessage(string.Empty, false);
        }
        catch (Exception ex)
        {
            Logger.Error("Preview failed.", ex);
            SetMessage($"Preview failed: {ex.Message}", true);
        }
        finally
        {
            _busy = false;
            IsPreviewing = false;
            CommandManager.InvalidateRequerySuggested();
            if (_previewPending) { _previewPending = false; SchedulePreview(); }
        }
    }

    private IEnumerable PreviewAllSteps(GroupingContext ctx, RuleSet set, List<GroupingPlan> plans, JobProgress progress)
    {
        var work = LiveSelected().Select(p => (p.Test, Row: new ProgressRow(p.Item.DisplayName, ClashesToRead(p.Item, set)))).ToList();
        foreach (var w in work) progress.AddRow(w.Row);
        for (int i = 0; i < work.Count; i++)
        {
            var (test, row) = work[i];
            progress.Step = $"Reading clash test {i + 1} of {work.Count}";
            progress.Start(row);
            yield return null;

            var plan = new GroupingPlan { Test = test, RuleSet = set };
            foreach (var step in GroupPlanner.PlanSteps(ctx, plan, 0, progress)) yield return step;
            plans.Add(plan);
            progress.Finish(row, $"{plan.Groups.Count:N0} groups");
        }
    }

    private static int ClashesToRead(ClashTestItem item, RuleSet set)
        => set.Mode == RegroupMode.RegroupAll ? item.TotalCount : item.UngroupedCount;

    private bool NeedsGridButMissing()
        => Chips.Any(c => c.Kind is RuleKind.Level or RuleKind.NearestGrid) && Context().Grid == null;

    private static string WhyNothing(List<ClashTestItem> tests, List<GroupingPlan> plans, RuleSet set)
    {
        int total = tests.Sum(t => t.TotalCount);
        int loose = tests.Sum(t => t.UngroupedCount);
        if (total == 0) return "The selected tests have no results. Run them in Clash Detective first.";
        if (set.Mode == RegroupMode.UngroupedOnly && loose == 0)
            return "Every clash is already in a group. Choose “Start over” above to regroup them.";
        if (plans.Sum(p => p.Considered) == 0 && plans.Sum(p => p.FilteredOut) > 0)
            return "None of the clashes have a status you've ticked. Check the statuses under More options.";
        if (plans.Sum(p => p.BelowMinimum) > 0)
            return $"Every group would have fewer than {set.MinGroupSize} clashes. Use fewer rules, or lower “Smallest group” under More options.";
        return "Nothing to group with these rules.";
    }

    // ── Apply ────────────────────────────────────────────────────────────

    public ICommand SelectAllCommand { get; }
    public ICommand SelectNoneCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand ApplyPickCommand { get; }
    public ICommand AddRuleCommand { get; }
    public ICommand SelectChipCommand { get; }
    public ICommand RemoveChipCommand { get; }
    public ICommand MoveChipLeftCommand { get; }
    public ICommand MoveChipRightCommand { get; }
    public ICommand ChangePropertyCommand { get; }
    public ICommand GroupCommand { get; }
    public ICommand UngroupCommand { get; }
    public ICommand ForgetCommand { get; }
    public ICommand SavePresetCommand { get; }
    public ICommand DeletePresetCommand { get; }
    public ICommand ToggleMoreCommand { get; }
    public ICommand RunTestCommand { get; }
    public ICommand PreviewAllCommand { get; }

    /// <summary>Runs a test that has no results yet, then ticks it so the preview shows its clashes.</summary>
    private void OnRunTest(ClashTestItem item)
    {
        _busy = true;
        try
        {
            SetMessage($"Running “{item.DisplayName}”…", false);
            var test = Live(item) ?? throw new InvalidOperationException("The test no longer exists.");
            using (new WaitCursor()) _dct.TestsRunTest(test);

            // Running a test replaces it in the document; look it up again by GUID.
            var live = Live(item);
            if (live != null) item.Refresh(live);
            item.IsSelected = item.TotalCount > 0;
            SetMessage(item.TotalCount > 0
                ? $"“{item.DisplayName}” found {item.TotalCount} clashes."
                : $"“{item.DisplayName}” ran and found no clashes. Check its Selection A and B in Clash Detective.", item.TotalCount == 0);
            _sticky = Message;
            _stickyWarn = MessageIsWarning;
        }
        catch (Exception ex)
        {
            Logger.Error("Running the test failed.", ex);
            SetMessage($"Couldn't run the test: {ex.Message}", true);
        }
        finally
        {
            _busy = false;
        }
        UpdateBanner();
        SchedulePreview();
    }

    private void OnGroup()
    {
        var tests = SelectedTests.ToList();
        var set = CurrentRuleSet();
        _busy = true;
        int grouped = 0, groups = 0, testsDone = 0;
        var plans = new List<GroupingPlan>();

        IEnumerable Steps(JobProgress progress)
        {
            var ctx = Context();
            // Each clash counts twice: once when it is read, once when it is moved into its group.
            var work = LiveSelected().Select(p => (p.Item, p.Test, Row: new ProgressRow(p.Item.DisplayName, 2 * ClashesToRead(p.Item, set)))).ToList();
            foreach (var w in work) progress.AddRow(w.Row);
            for (int i = 0; i < work.Count; i++)
            {
                var (item, test, row) = work[i];
                string which = work.Count == 1 ? string.Empty : $"Test {i + 1} of {work.Count}: ";
                progress.Step = which + "reading clashes";
                progress.Start(row);
                yield return null;

                var plan = new GroupingPlan { Test = test, RuleSet = set };
                foreach (var step in GroupPlanner.PlanSteps(ctx, plan, 0, progress)) yield return step;
                plans.Add(plan);
                if (plan.Groups.Count > 0)
                {
                    progress.Step = which + $"making {plan.Groups.Count:N0} groups";
                    progress.CanCancel = false; // a test is grouped completely or not at all
                    yield return SlicedJob.Redraw;
                    foreach (var step in ClashGroupWriter.ApplySteps(_doc, plan, progress)) yield return step;
                    progress.CanCancel = true;
                    item.Refresh(plan.Test);
                    grouped += plan.Grouped;
                    groups += plan.Groups.Count;
                }
                testsDone++;
                progress.Finish(row, plan.Groups.Count == 0 ? "nothing to group" : $"{plan.Grouped:N0} clashes in {plan.Groups.Count:N0} groups");
                yield return null;
            }
        }

        try
        {
            var progress = new JobProgress();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            bool finished = Ui.ProgressWindow.Run(null, "Group Clashes", progress, Steps(progress), HelpPages.GroupClashes);
            Logger.Info($"Group Clashes: {(finished ? "done" : "cancelled")}, {grouped} clashes in {groups} groups, {testsDone} of {progress.Rows.Count} tests, {clock.ElapsedMilliseconds} ms.");
            if (!finished)
            {
                SetMessage(groups == 0
                    ? "Cancelled. Nothing was grouped."
                    : $"Cancelled after {testsDone} of {progress.Rows.Count} tests: {grouped} clashes in {groups} groups. Ctrl+Z undoes each test.", true);
                _sticky = Message;
                _stickyWarn = true;
                UpdateBanner();
                _previewPending = false;
                SchedulePreview();
                return;
            }
            if (groups == 0)
            {
                // The quick preview can't tell that every group would be too small.
                SetMessage(WhyNothing(tests, plans, set), true);
                return;
            }
            var done = $"Done: {grouped} clashes in {groups} groups. Ctrl+Z undoes each test.";
            if (RememberRules)
            {
                try
                {
                    var live = LiveSelected();
                    RememberFor(live, set);
                    done += $" Rules remembered for {live.Count} test(s); Run All Clashes will group their new clashes the same way. Save the model to keep them.";
                }
                catch (Exception ex)
                {
                    Logger.Error("Remembering grouping failed.", ex);
                    done += $" (Couldn't remember the rules: {ex.Message})";
                }
            }
            SetMessage(done, false);
        }
        catch (Exception ex)
        {
            Logger.Error("Grouping failed.", ex);
            SetMessage($"Grouping failed: {ex.Message}", true);
        }
        finally
        {
            _busy = false;
        }
        _modeTouched = false;
        UpdateBanner();
        SchedulePreviewKeepingMessage();
    }

    private void OnUngroup()
    {
        var tests = SelectedTests.ToList();
        if (MessageBox.Show(
                $"Move every clash in {tests.Count} test(s) out of its group and delete the groups?\n\n" +
                "Group comments and assignments are lost. Ctrl+Z undoes it.",
                "Ungroup all", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;

        _busy = true;
        try
        {
            foreach (var (item, test) in LiveSelected()) item.Refresh(ClashGroupWriter.Explode(_doc, test));
            SetMessage($"Ungrouped {tests.Count} test(s).", false);
        }
        catch (Exception ex)
        {
            Logger.Error("Ungroup failed.", ex);
            SetMessage($"Ungroup failed: {ex.Message}", true);
        }
        finally
        {
            _busy = false;
        }
        _modeTouched = false;
        UpdateBanner();
        SchedulePreviewKeepingMessage();
    }

    /// <summary>Show this message after the next preview instead of the preview's own (used after a write).</summary>
    private string _sticky;
    private bool _stickyWarn;

    private void SchedulePreviewKeepingMessage()
    {
        _sticky = Message;
        _stickyWarn = MessageIsWarning;
        SchedulePreview();
    }

    public void Dispose()
    {
        _previewTimer.Stop();
        _refreshTimer.Stop();
        Detach();
    }

    private bool _isVisible = true, _stale;

    /// <summary>
    /// Closing the pane only hides it. While hidden, ignore document changes and
    /// catch up once when it is shown again.
    /// </summary>
    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            if (_isVisible == value) return;
            _isVisible = value;
            if (!value) { _previewTimer.Stop(); _refreshTimer.Stop(); return; }
            if (_stale) { _stale = false; _ctx = null; Safely("Refresh", RefreshTests); }
        }
    }

    private sealed class WaitCursor : IDisposable
    {
        private readonly System.Windows.Input.Cursor _old = Mouse.OverrideCursor;
        public WaitCursor() { Mouse.OverrideCursor = Cursors.Wait; }
        public void Dispose() { Mouse.OverrideCursor = _old; }
    }
}
