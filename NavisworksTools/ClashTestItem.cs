using System;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using Autodesk.Navisworks.Api.Clash;
using NavisworksClashGrouping.Grouping;

namespace NavisworksClashGrouping;

/// <summary>
/// A row in the test list. Deliberately holds no reference to the ClashTest itself:
/// Navisworks replaces (and disposes) test objects whenever a test is run, updated or
/// edited, so anything kept between user actions goes stale. Rows keep the test's
/// GUID and a snapshot of its counts; the live test is looked up by GUID when needed.
/// </summary>
public class ClashTestItem : INotifyPropertyChanged
{
    public Guid TestGuid { get; private set; }
    public string DisplayName { get; private set; }
    public int NewCount { get; private set; }
    public int UngroupedCount { get; private set; }
    public int TotalCount { get; private set; }
    public int GroupCount { get; private set; }
    public bool HasNew => NewCount > 0;
    public bool HasNoResults => TotalCount == 0;

    /// <summary>The grouping remembered for this test, e.g. "Level › Grid"; empty when none.</summary>
    public string Remembered { get; private set; } = "";
    public bool HasMemory => Remembered.Length > 0;

    public void SetMemory(string text)
    {
        Remembered = text ?? "";
        OnPropertyChanged(nameof(Remembered));
        OnPropertyChanged(nameof(HasMemory));
    }

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set { _isSelected = value; OnPropertyChanged(); }
    }

    public ClashTestItem(ClashTest test)
    {
        Refresh(test);
        _isSelected = UngroupedCount > 0;
    }

    /// <summary>Takes a fresh snapshot from a live test object.</summary>
    public void Refresh(ClashTest live)
    {
        TestGuid = live.Guid;
        DisplayName = live.DisplayName;
        var all = GroupPlanner.AllResults(live);
        TotalCount = all.Count;
        NewCount = all.Count(r => r.Status == ClashResultStatus.New);
        UngroupedCount = live.Children.OfType<ClashResult>().Count();
        GroupCount = live.Children.OfType<ClashResultGroup>().Count();
        OnPropertyChanged(string.Empty); // everything changed
    }

    /// <summary>One line that tells the user what state the test is in.</summary>
    public string Summary => TotalCount == 0
        ? "no results — run the test first"
        : GroupCount == 0
            ? $"{TotalCount} clashes, none grouped"
            : $"{TotalCount} clashes · {GroupCount} groups · {UngroupedCount} loose";

    public event PropertyChangedEventHandler PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
