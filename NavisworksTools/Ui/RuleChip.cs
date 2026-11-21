using System;
using System.Collections.Generic;
using NavisworksClashGrouping.Grouping;

namespace NavisworksClashGrouping;

/// <summary>
/// One "then by" step, shown as a chip. Clicking a chip opens a small editor for
/// the few rules that have settings (property, side, distance).
/// </summary>
public sealed class RuleChip : ObservableBase
{
    public static IReadOnlyList<Option<LengthUnit>> Units { get; } = new[]
    {
        new Option<LengthUnit>(LengthUnit.Inches, "in"),
        new Option<LengthUnit>(LengthUnit.Feet, "ft"),
        new Option<LengthUnit>(LengthUnit.Millimeters, "mm"),
        new Option<LengthUnit>(LengthUnit.Meters, "m"),
    };

    public static IReadOnlyList<Option<ItemSide>> PropertySides { get; } = new[]
    {
        new Option<ItemSide>(ItemSide.Item1, "Item 1"),
        new Option<ItemSide>(ItemSide.Item2, "Item 2"),
        new Option<ItemSide>(ItemSide.Pair, "Item 1 × Item 2"),
    };

    public static IReadOnlyList<Option<ItemSide>> ElementSides { get; } = new[]
    {
        new Option<ItemSide>(ItemSide.Either, "Either item"),
        new Option<ItemSide>(ItemSide.Item1, "Item 1 only"),
        new Option<ItemSide>(ItemSide.Item2, "Item 2 only"),
    };

    private readonly RuleDefinition _d;
    private bool _isSelected;

    public RuleChip(RuleDefinition d)
    {
        _d = d.Clone();
    }

    /// <summary>Raised when anything that changes the grouping is edited.</summary>
    public event Action Edited;

    public RuleKind Kind => _d.Kind;

    public ItemSide Side
    {
        get => _d.Side;
        set { if (_d.Side == value) return; _d.Side = value; Changed(); }
    }

    public string Category
    {
        get => _d.Category;
        set { if (_d.Category == value) return; _d.Category = value; Changed(); }
    }

    public string PropertyName
    {
        get => _d.PropertyName;
        set { if (_d.PropertyName == value) return; _d.PropertyName = value; Changed(); }
    }

    public double Distance
    {
        get => _d.Distance;
        set { value = Math.Max(0, value); if (_d.Distance == value) return; _d.Distance = value; Changed(); }
    }

    public LengthUnit Unit
    {
        get => _d.Unit;
        set { if (_d.Unit == value) return; _d.Unit = value; Changed(); }
    }

    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    public bool HasSettings => Kind is RuleKind.Property or RuleKind.SharedElement or RuleKind.Proximity or RuleKind.Zone;
    public bool ShowProperty => Kind == RuleKind.Property;
    public bool ShowSide => Kind is RuleKind.Property or RuleKind.SharedElement;
    public bool ShowDistance => Kind is RuleKind.Proximity or RuleKind.Zone;
    public IReadOnlyList<Option<ItemSide>> SideOptions => Kind == RuleKind.SharedElement ? ElementSides : PropertySides;
    public string PropertyText => $"{Category} › {PropertyName}";

    public string Label => Kind switch
    {
        RuleKind.Level => "Level",
        RuleKind.NearestGrid => "Grid",
        RuleKind.Room => "Room",
        RuleKind.ModelPair => "Model pair",
        RuleKind.SharedElement => Side switch
        {
            ItemSide.Item1 => "Same element (Item 1)",
            ItemSide.Item2 => "Same element (Item 2)",
            _ => "Same element",
        },
        RuleKind.Proximity => $"Nearby ≤ {Distance:0.##} {UnitLabel}",
        RuleKind.Zone => $"Zone {Distance:0.##} {UnitLabel}",
        RuleKind.Property => Side switch
        {
            ItemSide.Item2 => $"Item 2 {PropertyName}",
            ItemSide.Pair => $"{PropertyName} pair",
            _ => $"Item 1 {PropertyName}",
        },
        _ => Kind.ToString(),
    };

    private string UnitLabel => Unit switch
    {
        LengthUnit.Inches => "in", LengthUnit.Millimeters => "mm", LengthUnit.Meters => "m", _ => "ft",
    };

    public RuleDefinition ToDefinition() => _d.Clone();

    private void Changed()
    {
        OnPropertyChanged(string.Empty);
        Edited?.Invoke();
    }
}
