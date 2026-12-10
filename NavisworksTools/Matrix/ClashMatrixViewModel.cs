using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using NavisworksClashGrouping.Grouping;

namespace NavisworksClashGrouping.Matrix;

public sealed class ClashMatrixViewModel : ObservableBase
{
    private readonly Document _doc;
    private ClashMatrix _m;
    private bool _loading;

    public ObservableCollection<ClashMatrix> Saved { get; } = new();
    public ObservableCollection<TradeRowVm> Trades { get; } = new();
    public ObservableCollection<SourceRowVm> Sources { get; } = new();
    public System.ComponentModel.ICollectionView SourcesView { get; }
    public ObservableCollection<MatrixRowVm> Rows { get; } = new();
    public ObservableCollection<string> HeaderCodes { get; } = new();
    public ObservableCollection<PlanItem> Plan { get; } = new();
    public ObservableCollection<string> TestNames { get; } = new();

    public IReadOnlyList<Option<ClashTestType>> TestTypes { get; } = new[]
    {
        new Option<ClashTestType>(ClashTestType.Hard, "Hard"),
        new Option<ClashTestType>(ClashTestType.HardConservative, "Hard (conservative)"),
        new Option<ClashTestType>(ClashTestType.Clearance, "Clearance"),
        new Option<ClashTestType>(ClashTestType.Duplicate, "Duplicate"),
    };

    public IReadOnlyList<Option<LengthUnit>> Units { get; } = new[]
    {
        new Option<LengthUnit>(LengthUnit.Inches, "in"),
        new Option<LengthUnit>(LengthUnit.Feet, "ft"),
        new Option<LengthUnit>(LengthUnit.Millimeters, "mm"),
        new Option<LengthUnit>(LengthUnit.Meters, "m"),
    };

    /// <summary>Set by the window: asks for a file to open or save; null when cancelled.</summary>
    public Func<bool, string, string> AskFile { get; set; }

    public ClashMatrixViewModel(Document doc)
    {
        _doc = doc;
        foreach (var m in MatrixStore.Load()) Saved.Add(m);

        NewCommand = new RelayCommand(() => Load(new ClashMatrix { Unit = _m?.Unit ?? LengthUnit.Inches }));
        SaveCommand = new RelayCommand(SaveCurrent);
        DeleteCommand = new RelayCommand(DeleteCurrent, () => SelectedSaved != null);
        ImportCommand = new RelayCommand(Import);
        ExportCommand = new RelayCommand(Export);
        AddAsOneCommand = new RelayCommand(() => AddTicked(asOne: true), () => Sources.Any(x => x.IsChecked));
        AddEachCommand = new RelayCommand(() => AddTicked(asOne: false), () => Sources.Any(x => x.IsChecked));
        TickShownCommand = new RelayCommand(() => { foreach (var r in Shown()) r.IsChecked = true; });
        UntickCommand = new RelayCommand(() => { foreach (var r in Sources) r.IsChecked = false; }, () => Sources.Any(x => x.IsChecked));
        SourcesView = System.Windows.Data.CollectionViewSource.GetDefaultView(Sources);
        SourcesView.Filter = o => o is SourceRowVm r && Matches(r);
        RefreshCommand = new RelayCommand(RefreshDocument);
        TickAllCommand = new RelayCommand(() => SetAll(true), () => Trades.Count > 0);
        ClearAllCommand = new RelayCommand(() => SetAll(false), () => Trades.Count > 0);
        ApplyToTickedCommand = new RelayCommand(ApplyEditorToTicked, () => SelectedCell?.IsTicked == true);
        BuildCommand = new RelayCommand(Build, () => Plan.Any(p => p.Action is PlanAction.Create or PlanAction.Update));

        RefreshDocument();
        Load(Saved.FirstOrDefault()?.Clone() ?? new ClashMatrix());
        _selectedSaved = Saved.FirstOrDefault();
    }

    // ── Commands ─────────────────────────────────────────────────────────

    public ICommand NewCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand ImportCommand { get; }
    public ICommand ExportCommand { get; }
    public ICommand AddAsOneCommand { get; }
    public ICommand AddEachCommand { get; }
    public ICommand TickShownCommand { get; }
    public ICommand UntickCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand TickAllCommand { get; }
    public ICommand ClearAllCommand { get; }
    public ICommand ApplyToTickedCommand { get; }
    public ICommand BuildCommand { get; }

    // ── Saved matrices ───────────────────────────────────────────────────

    private ClashMatrix _selectedSaved;
    public ClashMatrix SelectedSaved
    {
        get => _selectedSaved;
        set
        {
            if (!Set(ref _selectedSaved, value) || value == null) return;
            Load(value.Clone());
        }
    }

    public string MatrixName
    {
        get => _m.Name;
        set { _m.Name = value; OnPropertyChanged(); }
    }

    private void SaveCurrent()
    {
        _m.Normalize();
        var existing = Saved.FirstOrDefault(s => string.Equals(s.Name, _m.Name, StringComparison.OrdinalIgnoreCase));
        var copy = _m.Clone();
        if (existing != null) Saved[Saved.IndexOf(existing)] = copy;
        else Saved.Add(copy);
        _selectedSaved = copy;
        OnPropertyChanged(nameof(SelectedSaved));
        Persist();
        SetMessage($"Saved \"{_m.Name}\".");
    }

    private void DeleteCurrent()
    {
        if (SelectedSaved == null) return;
        if (MessageBox.Show($"Delete the saved matrix \"{SelectedSaved.Name}\"?\nTests already built are not affected.",
                "Clash Matrix", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Saved.Remove(SelectedSaved);
        _selectedSaved = null;
        OnPropertyChanged(nameof(SelectedSaved));
        Persist();
        SetMessage("Deleted.");
    }

    private void Persist()
    {
        try { MatrixStore.Save(Saved); }
        catch (Exception ex)
        {
            Logger.Error("Could not save clash matrices.", ex);
            SetMessage("Could not save: " + ex.Message, true);
        }
    }

    private void Import()
    {
        var path = AskFile?.Invoke(false, null);
        if (path == null) return;
        try
        {
            var list = MatrixStore.Read(path);
            if (list.Count == 0) { SetMessage("That file has no matrix in it.", true); return; }
            foreach (var m in list)
            {
                var existing = Saved.FirstOrDefault(s => string.Equals(s.Name, m.Name, StringComparison.OrdinalIgnoreCase));
                if (existing != null) Saved[Saved.IndexOf(existing)] = m;
                else Saved.Add(m);
            }
            Persist();
            _selectedSaved = Saved.First(s => s.Name == list[0].Name);
            OnPropertyChanged(nameof(SelectedSaved));
            Load(list[0].Clone());
            SetMessage($"Imported {list.Count} matrix{(list.Count == 1 ? "" : "es")}.");
        }
        catch (Exception ex)
        {
            Logger.Error("Could not import clash matrix.", ex);
            SetMessage("Could not import: " + ex.Message, true);
        }
    }

    private void Export()
    {
        var path = AskFile?.Invoke(true, _m.Name);
        if (path == null) return;
        try
        {
            _m.Normalize();
            MatrixStore.Write(path, new List<ClashMatrix> { _m.Clone() });
            SetMessage("Exported to " + path);
        }
        catch (Exception ex)
        {
            Logger.Error("Could not export clash matrix.", ex);
            SetMessage("Could not export: " + ex.Message, true);
        }
    }

    // ── Load / document ──────────────────────────────────────────────────

    private void Load(ClashMatrix m)
    {
        _loading = true;
        _m = m;
        _m.Normalize();
        Trades.Clear();
        foreach (var t in _m.Trades) Trades.Add(new TradeRowVm(t, this));
        _loading = false;
        RefreshUsed();

        foreach (var name in new[]
                 {
                     nameof(MatrixName), nameof(NamePattern), nameof(StartNumber), nameof(NumberDigits),
                     nameof(FolderName), nameof(RulesFromTest), nameof(Unit), nameof(DefaultType),
                     nameof(DefaultTolerance), nameof(RunAfterBuild), nameof(UnitLabel), nameof(RenameExisting),
                 })
            OnPropertyChanged(name);
        Changed(structure: true);
    }

    private void RefreshDocument()
    {
        var ticked = new HashSet<string>(Sources.Where(r => r.IsChecked).Select(r => r.Entry.Key));
        Sources.Clear();
        foreach (var e in MatrixBuilder.ReadSources(_doc))
            Sources.Add(new SourceRowVm(e) { IsChecked = ticked.Contains(e.Key) });
        RefreshUsed();

        var keep = _m?.RulesFromTest ?? "";
        TestNames.Clear();
        TestNames.Add("");
        foreach (var t in ClashTestTree.AllTests(_doc).Select(t => t.DisplayName).Distinct()) TestNames.Add(t);
        if (_m != null) { _m.RulesFromTest = keep; OnPropertyChanged(nameof(RulesFromTest)); }

        if (_m != null) Changed(structure: false);
        OnPropertyChanged(nameof(SourcesHint));
    }

    public string SourcesHint
    {
        get
        {
            int f = Sources.Count(r => r.Entry.Kind == SourceKind.File), s = Sources.Count - f;
            return $"{f} model file{(f == 1 ? "" : "s")}" + (s > 0 ? $", {s} set{(s == 1 ? "" : "s")}" : "") + " in this model.";
        }
    }

    // ── Trades ───────────────────────────────────────────────────────────

    private string _filter = "";
    /// <summary>Text to find files and sets by, e.g. "WASTE" or "Duct".</summary>
    public string Filter
    {
        get => _filter;
        set { _filter = value ?? ""; OnPropertyChanged(); SourcesView.Refresh(); }
    }

    private bool Matches(SourceRowVm r)
    {
        if (string.IsNullOrWhiteSpace(_filter)) return true;
        return _filter.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .All(w => r.Entry.PathText.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
    }

    private IEnumerable<SourceRowVm> Shown() => Sources.Where(Matches);

    /// <summary>
    /// Ticked files/sets become trades: all of them as one trade (e.g. every WASTE floor),
    /// or one trade each.
    /// </summary>
    private void AddTicked(bool asOne)
    {
        var picked = Sources.Where(r => r.IsChecked).Select(r => r.Entry).ToList();
        if (picked.Count == 0) return;

        if (asOne)
        {
            var code = !string.IsNullOrWhiteSpace(_filter) ? _filter.Trim().ToUpperInvariant() : SuggestCode(picked[0]);
            AddTrade(code, picked);
        }
        else
        {
            foreach (var e in picked) AddTrade(SuggestCode(e), new[] { e });
        }
        foreach (var r in Sources) r.IsChecked = false;
        Changed(structure: true);
        RefreshUsed();
        SetMessage(asOne ? "Added 1 trade. Change its code on the left if you like." : $"Added {picked.Count} trades.");
    }

    internal void AddTickedTo(TradeRowVm row)
    {
        var picked = Sources.Where(r => r.IsChecked).Select(r => r.Entry).ToList();
        if (picked.Count == 0)
        {
            SetMessage("Tick files or sets in the list above first, then click + on the trade.");
            return;
        }
        foreach (var e in picked.Where(e => row.Trade.Sources.All(x => x.Key != e.Key)))
            row.Trade.Sources.Add(new TradeSource { Kind = e.Kind, Path = e.Path.ToList() });
        foreach (var r in Sources) r.IsChecked = false;
        row.Refresh();
        RefreshUsed();
        Changed(structure: false);
    }

    private void AddTrade(string code, IEnumerable<SourceEntry> entries)
    {
        var t = new MatrixTrade
        {
            Code = code,
            Sources = entries.Select(e => new TradeSource { Kind = e.Kind, Path = e.Path.ToList() }).ToList(),
        };
        _m.Trades.Add(t);
        Trades.Add(new TradeRowVm(t, this));
    }

    /// <summary>"FCH - DS - Electrical.nwc" → "Electrical"; "TCG_Sleeves.nwc" → "TCG_Sleeves".</summary>
    private static string SuggestCode(SourceEntry e)
    {
        var name = e.Name;
        if (e.Kind == SourceKind.File)
        {
            var ext = System.IO.Path.GetExtension(name);
            if (ext.Length is > 1 and <= 5) name = name.Substring(0, name.Length - ext.Length);
            int dash = name.LastIndexOf(" - ", StringComparison.Ordinal);
            if (dash > 0 && dash + 3 < name.Length) name = name.Substring(dash + 3);
        }
        return name.Trim();
    }

    /// <summary>Marks list entries already used by a trade.</summary>
    private void RefreshUsed()
    {
        var used = new HashSet<string>(_m?.Trades.SelectMany(t => t.Sources).Select(x => x.Key) ?? Enumerable.Empty<string>());
        foreach (var r in Sources) r.IsUsed = used.Contains(r.Entry.Key);
    }

    internal void MoveTrade(TradeRowVm row, int delta)
    {
        int i = Trades.IndexOf(row), j = i + delta;
        if (i < 0 || j < 0 || j >= Trades.Count) return;
        Trades.Move(i, j);
        var t = _m.Trades[i];
        _m.Trades.RemoveAt(i);
        _m.Trades.Insert(j, t);
        Changed(structure: true);
    }

    internal void RemoveTrade(TradeRowVm row)
    {
        Trades.Remove(row);
        _m.Trades.Remove(row.Trade);
        _m.Cells.RemoveAll(c => c.A == row.Trade.Id || c.B == row.Trade.Id);
        Changed(structure: true);
        RefreshUsed();
    }

    internal void TradeEdited() => Changed(structure: true);

    internal bool SourcesExist(MatrixTrade t) => t.Sources.Count > 0 && t.Sources.All(x => Sources.Any(r => r.Entry.Key == x.Key));

    // ── Matrix grid ──────────────────────────────────────────────────────

    private void RebuildGrid()
    {
        var keepA = SelectedCell?.A.Id;
        var keepB = SelectedCell?.B.Id;
        Rows.Clear();
        HeaderCodes.Clear();
        foreach (var t in _m.Trades) HeaderCodes.Add(t.Code);

        for (int i = 0; i < _m.Trades.Count; i++)
        {
            var row = new MatrixRowVm { Code = _m.Trades[i].Code };
            for (int j = 0; j < _m.Trades.Count; j++)
                row.Cells.Add(new MatrixCellVm(this, _m.Trades[i], _m.Trades[j], hidden: j < i));
            Rows.Add(row);
        }
        SelectedCell = Rows.SelectMany(r => r.Cells).FirstOrDefault(c => c.A.Id == keepA && c.B.Id == keepB);
    }

    internal MatrixCell CellFor(MatrixTrade a, MatrixTrade b) => _m.FindCell(a.Id, b.Id);

    internal void Toggle(MatrixCellVm vm, bool on)
    {
        var cell = _m.FindCell(vm.A.Id, vm.B.Id);
        if (on && cell == null)
            _m.Cells.Add(new MatrixCell { A = vm.A.Id, B = vm.B.Id, Type = _m.DefaultType, Tolerance = _m.DefaultTolerance });
        else if (!on && cell != null)
            _m.Cells.Remove(cell);
        SelectedCell = vm;
        vm.Refresh();
        Changed(structure: false);
    }

    private void SetAll(bool on)
    {
        foreach (var c in Rows.SelectMany(r => r.Cells).Where(c => !c.IsHidden))
        {
            var cell = _m.FindCell(c.A.Id, c.B.Id);
            if (on && cell == null)
                _m.Cells.Add(new MatrixCell { A = c.A.Id, B = c.B.Id, Type = _m.DefaultType, Tolerance = _m.DefaultTolerance });
            else if (!on && cell != null) _m.Cells.Remove(cell);
            c.Refresh();
        }
        RefreshEditor();
        Changed(structure: false);
    }

    private MatrixCellVm _selectedCell;
    public MatrixCellVm SelectedCell
    {
        get => _selectedCell;
        set
        {
            if (_selectedCell != null) _selectedCell.IsSelected = false;
            _selectedCell = value;
            if (_selectedCell != null) _selectedCell.IsSelected = true;
            OnPropertyChanged();
            RefreshEditor();
        }
    }

    private void RefreshEditor()
    {
        OnPropertyChanged(nameof(EditorVisible));
        OnPropertyChanged(nameof(EditorTitle));
        OnPropertyChanged(nameof(EditorType));
        OnPropertyChanged(nameof(EditorTolerance));
    }

    public bool EditorVisible => SelectedCell?.IsTicked == true;
    public string EditorTitle => SelectedCell == null ? "" : $"{SelectedCell.A.Code} vs {SelectedCell.B.Code}";

    public ClashTestType EditorType
    {
        get => SelectedCell?.Cell?.Type ?? _m.DefaultType;
        set
        {
            var c = SelectedCell?.Cell;
            if (c == null) return;
            c.Type = value;
            SelectedCell.Refresh();
            OnPropertyChanged();
            Changed(structure: false);
        }
    }

    public double EditorTolerance
    {
        get => SelectedCell?.Cell?.Tolerance ?? 0;
        set
        {
            var c = SelectedCell?.Cell;
            if (c == null) return;
            c.Tolerance = Math.Max(0, value);
            SelectedCell.Refresh();
            OnPropertyChanged();
            Changed(structure: false);
        }
    }

    private void ApplyEditorToTicked()
    {
        var src = SelectedCell?.Cell;
        if (src == null) return;
        foreach (var c in _m.Cells) { c.Type = src.Type; c.Tolerance = src.Tolerance; }
        foreach (var vm in Rows.SelectMany(r => r.Cells)) vm.Refresh();
        Changed(structure: false);
        SetMessage($"Every ticked pair is now {MatrixBuilder.Describe(src, _m.Unit)}.");
    }

    // ── Settings ─────────────────────────────────────────────────────────

    public string NamePattern { get => _m.NamePattern; set { _m.NamePattern = value; OnPropertyChanged(); Changed(false); } }
    public int StartNumber { get => _m.StartNumber; set { _m.StartNumber = Math.Max(0, value); OnPropertyChanged(); Changed(false); } }
    public int NumberDigits { get => _m.NumberDigits; set { _m.NumberDigits = Math.Max(1, Math.Min(4, value)); OnPropertyChanged(); Changed(false); } }
    public string FolderName { get => _m.FolderName; set { _m.FolderName = value ?? ""; OnPropertyChanged(); } }
    public string RulesFromTest { get => _m.RulesFromTest; set { _m.RulesFromTest = value ?? ""; OnPropertyChanged(); } }
    public bool RunAfterBuild { get => _m.RunAfterBuild; set { _m.RunAfterBuild = value; OnPropertyChanged(); } }
    public bool RenameExisting { get => _m.RenameExisting; set { _m.RenameExisting = value; OnPropertyChanged(); Changed(false); } }
    public ClashTestType DefaultType { get => _m.DefaultType; set { _m.DefaultType = value; OnPropertyChanged(); } }
    public double DefaultTolerance { get => _m.DefaultTolerance; set { _m.DefaultTolerance = Math.Max(0, value); OnPropertyChanged(); } }

    public LengthUnit Unit
    {
        get => _m.Unit;
        set
        {
            _m.Unit = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(UnitLabel));
            foreach (var vm in Rows.SelectMany(r => r.Cells)) vm.Refresh();
            Changed(false);
        }
    }

    public string UnitLabel => MatrixBuilder.UnitSymbol(_m.Unit);

    // ── Plan and build ───────────────────────────────────────────────────

    private void Changed(bool structure)
    {
        if (_loading) return;
        if (structure) RebuildGrid();
        Replan();
    }

    private void Replan()
    {
        Plan.Clear();
        try
        {
            foreach (var p in MatrixBuilder.Plan(_doc, _m)) Plan.Add(p);
        }
        catch (Exception ex)
        {
            Logger.Error("Clash matrix: planning failed.", ex);
            SetMessage("Could not read Clash Detective: " + ex.Message, true);
        }
        foreach (var t in Trades) t.RefreshMissing();
        OnPropertyChanged(nameof(PlanSummary));
    }

    public string PlanSummary
    {
        get
        {
            if (_m.Trades.Count == 0) return "Step 1: tick files or sets on the left and add them as trades.";
            if (Plan.Count == 0) return "Step 2: tick the pairs to clash in the matrix.";
            int n = Plan.Count(p => p.Action == PlanAction.Create), u = Plan.Count(p => p.Action == PlanAction.Update),
                ok = Plan.Count(p => p.Action == PlanAction.Unchanged), b = Plan.Count(p => p.Action == PlanAction.Blocked);
            var parts = new List<string>();
            if (n > 0) parts.Add($"{n} new");
            if (u > 0) parts.Add($"{u} to update");
            if (ok > 0) parts.Add($"{ok} already OK");
            if (b > 0) parts.Add($"{b} skipped (missing set)");
            return string.Join(" · ", parts);
        }
    }

    private void Build()
    {
        int n = Plan.Count(p => p.Action == PlanAction.Create), u = Plan.Count(p => p.Action == PlanAction.Update);
        var msg = $"Create {n} test{(n == 1 ? "" : "s")} and update {u}?" +
                  (u > 0 ? "\n\nUpdated tests keep their results and become out of date until they run again." : "") +
                  (_m.RunAfterBuild ? "\n\nThe tests will run straight after, which can take a while on big models." : "");
        if (MessageBox.Show(msg, "Clash Matrix", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return;

        MatrixBuilder.BuildResult r;
        var old = Mouse.OverrideCursor;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            r = MatrixBuilder.Apply(_doc, _m, Plan.ToList());
        }
        catch (Exception ex)
        {
            Logger.Error("Clash matrix: build failed.", ex);
            SetMessage("Build failed: " + ex.Message, true);
            return;
        }
        finally
        {
            Mouse.OverrideCursor = old;
        }

        RefreshDocument();
        var summary = $"Created {r.Created}, updated {r.Updated}" + (r.Ran > 0 ? $", ran {r.Ran}" : "") + ".";
        if (r.Notes.Count > 0) summary += " " + string.Join(" ", r.Notes);
        if (r.Errors.Count > 0)
        {
            SetMessage(summary + $" {r.Errors.Count} problem(s). Details are in {Logger.LogFilePath}", true);
            MessageBox.Show(string.Join("\n", r.Errors.Take(15)), "Clash Matrix", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        else SetMessage(summary);
    }

    // ── Status line ──────────────────────────────────────────────────────

    private string _message = "";
    private bool _messageIsError;
    public string Message { get => _message; private set => Set(ref _message, value); }
    public bool MessageIsError { get => _messageIsError; private set => Set(ref _messageIsError, value); }

    private void SetMessage(string text, bool error = false)
    {
        Message = text;
        MessageIsError = error;
    }
}

public sealed class TradeRowVm : ObservableBase
{
    private readonly ClashMatrixViewModel _owner;
    public MatrixTrade Trade { get; }

    public TradeRowVm(MatrixTrade trade, ClashMatrixViewModel owner)
    {
        Trade = trade;
        _owner = owner;
        UpCommand = new RelayCommand(() => owner.MoveTrade(this, -1));
        DownCommand = new RelayCommand(() => owner.MoveTrade(this, +1));
        RemoveCommand = new RelayCommand(() => owner.RemoveTrade(this));
        AddTickedCommand = new RelayCommand(() => owner.AddTickedTo(this));
    }

    public string Code
    {
        get => Trade.Code;
        set
        {
            var v = (value ?? "").Trim();
            if (v.Length == 0 || v == Trade.Code) return;
            Trade.Code = v;
            OnPropertyChanged();
            _owner.TradeEdited();
        }
    }

    public string SourcesText => Trade.SourcesText;
    public bool IsMissing { get; private set; }
    public void RefreshMissing() { IsMissing = !_owner.SourcesExist(Trade); OnPropertyChanged(nameof(IsMissing)); }
    public void Refresh() { OnPropertyChanged(nameof(SourcesText)); RefreshMissing(); }
    public ICommand AddTickedCommand { get; }

    public ICommand UpCommand { get; }
    public ICommand DownCommand { get; }
    public ICommand RemoveCommand { get; }
}

public sealed class SourceRowVm : ObservableBase
{
    public SourceEntry Entry { get; }
    public SourceRowVm(SourceEntry entry) { Entry = entry; }

    private bool _isChecked;
    public bool IsChecked { get => _isChecked; set => Set(ref _isChecked, value); }

    private bool _isUsed;
    /// <summary>Already part of a trade.</summary>
    public bool IsUsed { get => _isUsed; set => Set(ref _isUsed, value); }
}

public sealed class MatrixRowVm
{
    public string Code { get; set; }
    public ObservableCollection<MatrixCellVm> Cells { get; } = new();
}

public sealed class MatrixCellVm : ObservableBase
{
    private readonly ClashMatrixViewModel _owner;
    public MatrixTrade A { get; }
    public MatrixTrade B { get; }
    public bool IsHidden { get; }

    public MatrixCellVm(ClashMatrixViewModel owner, MatrixTrade a, MatrixTrade b, bool hidden)
    {
        _owner = owner;
        A = a;
        B = b;
        IsHidden = hidden;
        SelectCommand = new RelayCommand(() => owner.SelectedCell = this);
    }

    public MatrixCell Cell => IsHidden ? null : _owner.CellFor(A, B);

    public bool IsTicked
    {
        get => Cell != null;
        set { if (!IsHidden && value != IsTicked) _owner.Toggle(this, value); }
    }

    private bool _isSelected;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    public string Label
    {
        get
        {
            var c = Cell;
            if (c == null) return "";
            var prefix = c.Type switch
            {
                ClashTestType.Clearance => "C ",
                ClashTestType.Duplicate => "D ",
                ClashTestType.HardConservative => "HC ",
                _ => "",
            };
            return prefix + MatrixBuilder.Fmt(c.Tolerance);
        }
    }

    /// <summary>Hard, HardConservative, Clearance, Duplicate or empty, for colouring the cell.</summary>
    public string Kind => Cell?.Type.ToString() ?? "";

    public string ToolTip => IsHidden ? null
        : $"{A.Code} vs {B.Code}" + (Cell != null ? $"\n{MatrixBuilder.Describe(Cell, _owner.Unit)}" : "\nNot clashed. Tick to add a test.");

    public ICommand SelectCommand { get; }

    public void Refresh()
    {
        OnPropertyChanged(nameof(IsTicked));
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(Kind));
        OnPropertyChanged(nameof(ToolTip));
    }
}
