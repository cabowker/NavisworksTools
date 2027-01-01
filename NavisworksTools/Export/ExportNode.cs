using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace NavisworksClashGrouping.Export;

public enum ExportNodeKind { Test, Group, Clash, Folder, Viewpoint }

/// <summary>
/// A row in the exporter's tree: a test, group or folder (with children), or a clash or
/// viewpoint (with a <see cref="ClashRecord"/>). A viewpoint of a clash group has the
/// group's clashes as children instead. Ticking a row ticks the visible rows
/// under it; a parent shows a partial tick when only some of its rows are ticked.
/// </summary>
public sealed class ExportNode : ObservableBase
{
    public ExportNodeKind Kind { get; }
    public string Name { get; }
    public ClashRecord Record { get; }
    public ExportNode Parent { get; private set; }
    public ObservableCollection<ExportNode> Children { get; } = new();

    /// <summary>False for a viewpoint with no clash to export: shown greyed out.</summary>
    public bool IsEnabled { get; }

    /// <summary>Why a disabled row cannot be exported.</summary>
    public string Note { get; }

    /// <summary>
    /// An alternative listed under a viewpoint whose clash was found from its camera. Ticking the
    /// viewpoint leaves it alone; the user can tick it.
    /// </summary>
    public bool IsAlternative { get; set; }

    /// <summary>
    /// A viewpoint whose match is weak. Ticking its folder leaves it alone, so it is only exported
    /// once the user has ticked it.
    /// </summary>
    public bool IsUnsure { get; set; }

    /// <summary>What a viewpoint's camera shows, such as "likely 0004 - Level 2"; goes before the count.</summary>
    public string Likely { get; set; }

    public ExportNode(ExportNodeKind kind, string name, ClashRecord record = null, bool enabled = true, string note = null)
    {
        Kind = kind;
        Name = string.IsNullOrWhiteSpace(name) ? "(unnamed)" : name;
        Record = record;
        IsEnabled = enabled;
        Note = note;
    }

    /// <summary>A clash, or a viewpoint that isn't of a group.</summary>
    public bool IsLeaf => Kind == ExportNodeKind.Clash || (Kind == ExportNodeKind.Viewpoint && Children.Count == 0);

    public ExportNode Add(ExportNode child)
    {
        child.Parent = this;
        Children.Add(child);
        return child;
    }

    // ── Display ──────────────────────────────────────────────────────────

    private string _detail = string.Empty;
    /// <summary>Right-hand text: status and assignee for a clash, a count for a container.</summary>
    public string Detail { get => _detail; private set => Set(ref _detail, value); }

    private bool _isExpanded;
    public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value); }

    private bool _isVisible = true;
    public bool IsVisible { get => _isVisible; private set => Set(ref _isVisible, value); }

    // ── Ticks ────────────────────────────────────────────────────────────

    private bool? _isChecked = false;
    public bool? IsChecked
    {
        get => _isChecked;
        set
        {
            SetCheckedDown(value == true);
            Parent?.RecalcUp();
        }
    }

    private bool Counts => IsVisible && IsEnabled;

    private void SetCheckedDown(bool value)
    {
        if (IsLeaf)
        {
            if (IsEnabled) SetChecked(value);
            return;
        }
        var rows = Children.Where(c => c.Counts).ToList();
        // Unticking clears everything. Ticking takes the best match, or the next best if a filter hides it.
        if (value && rows.Any(c => c.IsAlternative))
            rows = rows.Any(c => !c.IsAlternative) ? rows.Where(c => !c.IsAlternative).ToList() : rows.Take(1).ToList();
        foreach (var c in rows.Where(c => !value || !c.IsUnsure)) c.SetCheckedDown(value);
        Recalc();
    }

    private void RecalcUp()
    {
        Recalc();
        Parent?.RecalcUp();
    }

    private void Recalc()
    {
        if (IsLeaf) return;
        var shown = Children.Where(c => c.Counts).ToList();
        var main = shown.Where(c => !c.IsAlternative && !c.IsUnsure).ToList();
        bool? state = shown.All(c => c._isChecked == false) ? false
            : main.Count > 0 ? main.All(c => c._isChecked == true) ? true : null
            : shown[0].IsUnsure ? shown.All(c => c._isChecked == true) ? true : null
            : shown.Any(c => c._isChecked == true) ? true : null; // only alternatives: any one will do
        SetChecked(state);
    }

    private void SetChecked(bool? value)
    {
        if (_isChecked == value) return;
        _isChecked = value;
        OnPropertyChanged(nameof(IsChecked));
    }

    // ── Filtering ────────────────────────────────────────────────────────

    /// <summary>
    /// Shows the rows whose clash passes <paramref name="keep"/>, hides the rest, and
    /// refreshes counts and partial ticks. Returns the number of visible clashes.
    /// Hidden rows keep their tick but are not exported.
    /// </summary>
    public int ApplyFilter(Func<ClashRecord, bool> keep, bool showDisabled)
    {
        if (IsLeaf)
        {
            IsVisible = Record != null ? keep(Record) : showDisabled;
            Detail = Record != null
                ? (string.IsNullOrEmpty(Record.AssignedTo) ? Record.Status : $"{Record.Status} · {Record.AssignedTo}")
                : Note ?? string.Empty;
            return IsVisible && IsEnabled ? 1 : 0;
        }

        // Alternatives are filtered too, but not counted: ticking this row doesn't tick them.
        int n = 0;
        foreach (var c in Children)
        {
            int shown = c.ApplyFilter(keep, showDisabled);
            if (!c.IsAlternative && !c.IsUnsure) n += shown;
        }
        int unsure = Kind == ExportNodeKind.Folder
            ? SelfAndDescendants().Count(d => d.IsUnsure && d.IsVisible) : 0;
        IsVisible = Children.Any(c => c.IsVisible);
        string count = n == 1 ? "1 clash" : $"{n} clashes";
        Detail = Likely == null ? count : n == 0 ? "see the clashes below" : $"{Likely} · {count}";
        if (unsure > 0) Detail += $" · {unsure} not sure";
        Recalc();
        return n;
    }

    /// <summary>Ticked, visible, exportable clashes under this row (or this row itself).</summary>
    public IEnumerable<ClashRecord> TickedRecords()
    {
        if (IsLeaf)
        {
            if (IsVisible && IsEnabled && _isChecked == true && Record != null) yield return Record;
            yield break;
        }
        foreach (var c in Children)
            foreach (var r in c.TickedRecords())
                yield return r;
    }

    public IEnumerable<ExportNode> SelfAndDescendants()
    {
        yield return this;
        foreach (var c in Children)
            foreach (var d in c.SelfAndDescendants())
                yield return d;
    }
}
